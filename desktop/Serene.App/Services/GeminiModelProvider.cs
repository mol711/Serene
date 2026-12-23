#nullable enable
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// System Core abstraction for LLM providers behind Pipe A's model.generate (message-contract 5.1, 5.6).
internal interface IModelProvider : IDisposable
{
    Task<ModelGenerateResultPayload> GenerateAsync(
        ModelGeneratePayload request,
        CancellationToken cancellationToken = default);
}

// Gemini Interactions API provider (A5):
// - POST https://generativelanguage.googleapis.com/v1beta/interactions
// - Headers: x-goog-api-key, Content-Type: application/json, Api-Revision: 2026-05-20
// - Default model: gemini-3.5-flash-lite (overridable via SERENE_GEMINI_MODEL)
// - API key from SERENE_GEMINI_API_KEY (never logged, never in URLs or exception messages)
// - Classifies all failures into message-contract §5.6 error codes per A5 specification.
internal sealed class GeminiModelProvider : IModelProvider
{
    public const string DefaultEndpointUrl = "https://generativelanguage.googleapis.com/v1beta/interactions";
    public const string ApiRevisionHeaderName = "Api-Revision";
    public const string ApiRevisionValue = "2026-05-20";
    public const string ApiKeyHeaderName = "x-goog-api-key";
    public const string ApiKeyEnvironmentVariable = "SERENE_GEMINI_API_KEY";
    public const string ModelEnvironmentVariable = "SERENE_GEMINI_MODEL";
    public const string DefaultModel = "gemini-3.5-flash-lite";
    public const int MaxResponseBytes = 16 * 1024 * 1024;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly HttpClient httpClient;
    private readonly bool ownsHttpClient;
    private readonly string rawEndpointUrl;
    private readonly Func<string?> apiKeyProvider;
    private readonly Func<string?> modelProvider;
    private readonly Func<int> defaultTimeoutMsProvider;
    private readonly Func<JObject?> responseFormatProvider;
    private readonly Action<string> log;
    private int disposed;

    public GeminiModelProvider(
        HttpMessageHandler? messageHandler = null,
        Func<string?>? apiKeyProvider = null,
        Func<string?>? modelProvider = null,
        Func<int>? defaultTimeoutMsProvider = null,
        Func<JObject?>? responseFormatProvider = null,
        string? endpointUrl = DefaultEndpointUrl,
        Action<string>? log = null)
    {
        httpClient = messageHandler is null
            ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }, disposeHandler: true)
            : new HttpClient(messageHandler, disposeHandler: false);
        httpClient.Timeout = Timeout.InfiniteTimeSpan;
        ownsHttpClient = true;
        rawEndpointUrl = string.IsNullOrWhiteSpace(endpointUrl) ? DefaultEndpointUrl : endpointUrl.Trim();
        this.apiKeyProvider = apiKeyProvider ?? (() => Environment.GetEnvironmentVariable(ApiKeyEnvironmentVariable));
        this.modelProvider = modelProvider ?? ResolveModelFromEnvironment;
        this.defaultTimeoutMsProvider = defaultTimeoutMsProvider ?? LlmDialogueResponder.ResolveTimeoutMsFromEnvironment;
        this.responseFormatProvider = responseFormatProvider ?? DialogueOutputSchema.CreateResponseFormat;
        this.log = log ?? (_ => { });
    }

    public static GeminiModelProvider FromEnvironment(Action<string>? log = null) =>
        new(log: log);

    public static string ResolveModelFromEnvironment()
    {
        string? configured = Environment.GetEnvironmentVariable(ModelEnvironmentVariable);
        return string.IsNullOrWhiteSpace(configured) ? DefaultModel : configured.Trim();
    }

    public async Task<ModelGenerateResultPayload> GenerateAsync(
        ModelGeneratePayload request,
        CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));

        AiEndpointValidationResult endpointValidation = AiEndpointValidator.Validate(rawEndpointUrl);
        if (!endpointValidation.IsValid || endpointValidation.Uri is null)
        {
            log($"Gemini generate blocked: invalid endpoint ({endpointValidation.ErrorKind}).");
            return ErrorResult(
                ModelErrorCodes.ProviderError,
                "invalid_endpoint",
                "Configured endpoint URL is not allowed.");
        }

        string? rawKey = apiKeyProvider();
        string? apiKey = string.IsNullOrWhiteSpace(rawKey) ? null : rawKey.Trim();
        if (apiKey is null)
        {
            log("Gemini generate skipped: auth_failed (missing_api_key).");
            return ErrorResult(
                ModelErrorCodes.AuthFailed,
                "missing_api_key",
                "Gemini API key is not configured.");
        }
        if (ContainsHeaderControlChars(apiKey))
        {
            log("Gemini generate skipped: auth_failed (invalid_api_key).");
            return ErrorResult(
                ModelErrorCodes.AuthFailed,
                "invalid_api_key",
                "Gemini API key contains invalid characters.");
        }

        string? configuredModel = modelProvider();
        string model = string.IsNullOrWhiteSpace(configuredModel) ? DefaultModel : configuredModel.Trim();
        int timeoutMs = request.TimeoutMs is > 0 ? request.TimeoutMs.Value : ResolveDefaultTimeoutMs();

        JObject? requestBody = BuildRequestBody(model, request.Messages, responseFormatProvider());
        if (requestBody is null)
        {
            return ErrorResult(
                ModelErrorCodes.ProviderError,
                "invalid_request",
                "model.generate requires at least one non-system message.");
        }

        string serializedBody = requestBody.ToString(Formatting.None);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpointValidation.Uri)
        {
            Content = new StringContent(serializedBody, Utf8NoBom, "application/json")
        };
        httpRequest.Headers.TryAddWithoutValidation(ApiKeyHeaderName, apiKey);
        httpRequest.Headers.TryAddWithoutValidation(ApiRevisionHeaderName, ApiRevisionValue);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);

        try
        {
            log($"Gemini request start: model={model} timeoutMs={timeoutMs}");
            using HttpResponseMessage response = await httpClient
                .SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            string responseBody = await ReadBoundedStringAsync(response.Content, MaxResponseBytes, timeoutCts.Token)
                .ConfigureAwait(false);

            int statusCode = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                ModelError classified = ClassifyHttpError(statusCode, responseBody, response.ReasonPhrase, apiKey);
                log($"Gemini request error: model={model} code={classified.Code} providerCode={classified.ProviderCode}");
                return new ModelGenerateResultPayload { Error = classified };
            }

            return ParseSuccessResponse(statusCode, responseBody, apiKey);
        }
        catch (InvalidDataException ex) when (string.Equals(ex.Message, "response_too_large", StringComparison.Ordinal))
        {
            log($"Gemini response exceeded {MaxResponseBytes} bytes: model={model}");
            return ErrorResult(ModelErrorCodes.ProviderError, "response_too_large", "API response exceeded the maximum allowed size.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log($"Gemini request cancelled: model={model}");
            return ErrorResult(ModelErrorCodes.Cancelled, "cancelled", "Generation was cancelled.");
        }
        catch (OperationCanceledException)
        {
            log($"Gemini request timed out: model={model} timeoutMs={timeoutMs}");
            return ErrorResult(ModelErrorCodes.Timeout, "timeout", $"Request timed out after {timeoutMs} ms.");
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode.HasValue)
            {
                ModelError classified = ClassifyHttpError((int)ex.StatusCode.Value, null, ex.Message, apiKey);
                log($"Gemini HTTP exception: model={model} code={classified.Code} providerCode={classified.ProviderCode}");
                return new ModelGenerateResultPayload { Error = classified };
            }
            string safeMessage = RedactSecret(ex.Message, apiKey);
            log($"Gemini network failure: model={model} ({ex.GetType().Name})");
            return ErrorResult(ModelErrorCodes.Network, "network", safeMessage);
        }
        catch (IOException ex)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                log($"Gemini request cancelled during IO: model={model}");
                return ErrorResult(ModelErrorCodes.Cancelled, "cancelled", "Generation was cancelled.");
            }
            if (timeoutCts.IsCancellationRequested)
            {
                log($"Gemini request timed out during IO: model={model} timeoutMs={timeoutMs}");
                return ErrorResult(ModelErrorCodes.Timeout, "timeout", $"Request timed out after {timeoutMs} ms.");
            }
            string safeMessage = RedactSecret(ex.Message, apiKey);
            log($"Gemini IO network failure: model={model} ({ex.GetType().Name})");
            return ErrorResult(ModelErrorCodes.Network, "network", safeMessage);
        }
    }

    // Converts contract messages[] (system/user/assistant) into Gemini Interactions API request body (Api-Revision: 2026-05-20).
    // Does not send temperature/top_p/top_k (ignored on 3.6+ and will become 400).
    public static JObject? BuildRequestBody(string model, IReadOnlyList<ModelMessage>? messages, JObject? responseFormat)
    {
        if (messages is null || messages.Count == 0) return null;

        var leadingSystem = new List<string>();
        var inputSteps = new JArray();

        foreach (ModelMessage message in messages)
        {
            if (message is null || string.IsNullOrEmpty(message.Text)) continue;
            string role = (message.Role ?? string.Empty).Trim().ToLowerInvariant();

            if (role == ModelRoles.System)
            {
                if (inputSteps.Count == 0)
                {
                    leadingSystem.Add(message.Text);
                }
                else
                {
                    inputSteps.Add(CreateTextStep("system_input", message.Text));
                }
            }
            else if (role == ModelRoles.Assistant)
            {
                inputSteps.Add(CreateTextStep("model_output", message.Text));
            }
            else
            {
                inputSteps.Add(CreateTextStep("user_input", message.Text));
            }
        }

        if (inputSteps.Count == 0) return null;

        var body = new JObject
        {
            ["model"] = model,
            ["store"] = false
        };

        if (leadingSystem.Count > 0)
        {
            body["system_instruction"] = string.Join("\n\n", leadingSystem);
        }

        body["input"] = inputSteps;

        if (responseFormat is not null)
        {
            body["response_format"] = responseFormat.DeepClone();
        }

        return body;
    }

    // Classifies an HTTP error response into message-contract §5.6 error codes per A5 specification.
    public static ModelError ClassifyHttpError(int statusCode, string? responseBody, string? fallbackMessage, string? apiKeyToRedact = null)
    {
        string rawCode = string.Empty;
        string? rawMessage = null;

        if (!string.IsNullOrWhiteSpace(responseBody))
        {
            try
            {
                var root = JObject.Parse(responseBody);
                if (root["error"] is JObject errorObj)
                {
                    rawCode = ReadErrorCodeString(errorObj["code"]);
                    if (errorObj["message"] is JValue msgVal && msgVal.Type == JTokenType.String)
                        rawMessage = (string?)msgVal;
                }
            }
            catch (JsonException)
            {
                // Non-JSON error body (e.g., proxy HTML page).
            }
        }

        string normalized = rawCode.ToLowerInvariant();
        string providerCode = string.IsNullOrEmpty(rawCode)
            ? statusCode.ToString(CultureInfo.InvariantCulture)
            : $"{statusCode.ToString(CultureInfo.InvariantCulture)} {rawCode}";

        string classifiedCode = MapStatusAndProviderCode(statusCode, normalized);
        string messageSource = !string.IsNullOrWhiteSpace(rawMessage)
            ? rawMessage!
            : !string.IsNullOrWhiteSpace(fallbackMessage)
                ? fallbackMessage!
                : $"Gemini API error ({providerCode}).";

        return new ModelError
        {
            Code = classifiedCode,
            ProviderCode = RedactSecret(providerCode, apiKeyToRedact),
            Message = RedactSecret(messageSource, apiKeyToRedact)
        };
    }

    public static string MapStatusAndProviderCode(int statusCode, string normalizedErrorCode)
    {
        switch (statusCode)
        {
            case 401:
                return normalizedErrorCode is "authentication" or "unauthenticated"
                    ? ModelErrorCodes.AuthFailed
                    : ModelErrorCodes.ProviderError;

            case 403:
                return normalizedErrorCode == "permission_denied"
                    ? ModelErrorCodes.AuthFailed
                    : ModelErrorCodes.ProviderError;

            case 402:
                return normalizedErrorCode == "payment_required"
                    ? ModelErrorCodes.QuotaExceeded
                    : ModelErrorCodes.ProviderError;

            case 429:
                return normalizedErrorCode == "quota_exceeded"
                    ? ModelErrorCodes.QuotaExceeded
                    : ModelErrorCodes.RateLimited;

            case 400:
                return normalizedErrorCode is "safety" or "jailbreak" or "prohibited_content" or "blocklist"
                    ? ModelErrorCodes.BlockedBySafety
                    : ModelErrorCodes.ProviderError;

            case 504:
                return normalizedErrorCode == "deadline_exceeded"
                    ? ModelErrorCodes.Timeout
                    : ModelErrorCodes.ProviderError;

            case 499:
                return normalizedErrorCode is "cancelled" or "canceled"
                    ? ModelErrorCodes.Cancelled
                    : ModelErrorCodes.ProviderError;

            default:
                return ModelErrorCodes.ProviderError;
        }
    }

    public static string RedactSecret(string? text, string? secret)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (string.IsNullOrWhiteSpace(secret)) return text;

        string result = text.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
        string trimmed = secret.Trim();
        if (!string.IsNullOrEmpty(trimmed) && !string.Equals(trimmed, secret, StringComparison.Ordinal))
        {
            result = result.Replace(trimmed, "[REDACTED]", StringComparison.Ordinal);
        }
        return result;
    }

    private ModelGenerateResultPayload ParseSuccessResponse(int statusCode, string responseBody, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            log($"Gemini returned empty body (HTTP {statusCode}).");
            return ErrorResult(
                ModelErrorCodes.ProviderError,
                $"{statusCode} empty_response",
                "Gemini API returned an empty response body.");
        }

        JObject root;
        try
        {
            root = JObject.Parse(responseBody);
        }
        catch (JsonException)
        {
            log($"Gemini returned non-JSON body (HTTP {statusCode}).");
            return ErrorResult(
                ModelErrorCodes.ProviderError,
                $"{statusCode} invalid_response",
                "Gemini API returned a non-JSON response.");
        }

        if (root["error"] is JObject)
        {
            ModelError classified = ClassifyHttpError(statusCode, responseBody, null, apiKey);
            log($"Gemini 2xx payload carried error: code={classified.Code} providerCode={classified.ProviderCode}");
            return new ModelGenerateResultPayload { Error = classified };
        }

        string? extracted = ExtractOutputText(root);
        if (string.IsNullOrWhiteSpace(extracted))
        {
            log($"Gemini response contained no output text (HTTP {statusCode}).");
            return ErrorResult(
                ModelErrorCodes.ProviderError,
                $"{statusCode} empty_output",
                "Gemini API response contained no text output.");
        }

        return new ModelGenerateResultPayload { Text = extracted };
    }

    // Extracts assistant text from Interactions API response (steps schema for Api-Revision: 2026-05-20, with outputs fallback).
    public static string? ExtractOutputText(JObject root)
    {
        if (root is null) return null;

        var parts = new List<string>();
        if (root["steps"] is JArray steps)
        {
            foreach (JToken stepToken in steps)
            {
                if (stepToken is not JObject step) continue;
                string stepType = ReadLowerString(step["type"]);
                if (stepType == "thought") continue;

                if (stepType == "model_output")
                {
                    AppendContentTexts(step["content"], parts);
                }
                else if (stepType == "text" && step["text"] is JValue directText && directText.Type == JTokenType.String)
                {
                    string? text = (string?)directText;
                    if (!string.IsNullOrEmpty(text)) parts.Add(text);
                }
            }
        }

        if (parts.Count == 0 && root["outputs"] is JArray outputs)
        {
            AppendContentTexts(outputs, parts);
        }

        return parts.Count == 0 ? null : string.Concat(parts);
    }

    private static void AppendContentTexts(JToken? token, List<string> parts)
    {
        if (token is JValue strVal && strVal.Type == JTokenType.String)
        {
            string? text = (string?)strVal;
            if (!string.IsNullOrEmpty(text)) parts.Add(text);
            return;
        }
        if (token is not JArray items) return;

        foreach (JToken itemToken in items)
        {
            if (itemToken is not JObject item) continue;
            string itemType = ReadLowerString(item["type"]);
            if (itemType == "text" && item["text"] is JValue textVal && textVal.Type == JTokenType.String)
            {
                string? text = (string?)textVal;
                if (!string.IsNullOrEmpty(text)) parts.Add(text);
            }
        }
    }

    private static JObject CreateTextStep(string stepType, string text) => new()
    {
        ["type"] = stepType,
        ["content"] = new JArray
        {
            new JObject
            {
                ["type"] = "text",
                ["text"] = text
            }
        }
    };

    private static string ReadErrorCodeString(JToken? token)
    {
        if (token is null || token.Type == JTokenType.Null) return string.Empty;
        string? raw = token.Type == JTokenType.String ? (string?)token : token.ToString();
        return raw?.Trim() ?? string.Empty;
    }

    private static string ReadLowerString(JToken? token) =>
        token is JValue val && val.Type == JTokenType.String
            ? (((string?)val) ?? string.Empty).Trim().ToLowerInvariant()
            : string.Empty;

    internal static bool ContainsHeaderControlChars(string value)
    {
        foreach (char ch in value)
        {
            if (ch == '\r' || ch == '\n' || ch == '\0')
                return true;
        }
        return false;
    }

    internal static async Task<string> ReadBoundedStringAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        byte[] bytes = await ReadBoundedBytesAsync(content, maxBytes, cancellationToken).ConfigureAwait(false);
        Encoding encoding = Encoding.UTF8;
        string? charset = content.Headers.ContentType?.CharSet;
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try { encoding = Encoding.GetEncoding(charset.Trim().Trim('"')); }
            catch (ArgumentException) { encoding = Encoding.UTF8; }
        }
        return encoding.GetString(bytes);
    }

    internal static async Task<byte[]> ReadBoundedBytesAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long declared && declared > maxBytes)
            throw new InvalidDataException("response_too_large");

        using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[16384];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException("response_too_large");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private int ResolveDefaultTimeoutMs()
    {
        int value = defaultTimeoutMsProvider();
        return value > 0 ? value : ModelGeneratePayload.DefaultTimeoutMs;
    }

    private static ModelGenerateResultPayload ErrorResult(string code, string providerCode, string message) => new()
    {
        Error = new ModelError
        {
            Code = code,
            ProviderCode = providerCode,
            Message = message
        }
    };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        if (ownsHttpClient) httpClient.Dispose();
    }
}
