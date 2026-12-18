#nullable enable
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Shared.Contract;

namespace Serene.Desktop;

internal enum OpenAiResponseFormatMode
{
    JsonSchema,
    JsonObject,
    None
}

// OpenAI-compatible Chat Completions provider (U2 §3):
// - POST {endpoint}/chat/completions
// - Maps messages[].role directly to system / user / assistant
// - Sends Authorization: Bearer <key> only when an API key is configured (omitted for Ollama, etc.)
// - Requests structured JSON via json_schema -> retries once with json_object on 400 -> retries once
//   without response_format on 400, and remembers the working mode per endpoint for the process lifetime.
// - Validates the endpoint URL immediately before sending (U2 §4) and redacts secrets from all errors/logs.
internal sealed class OpenAiCompatibleModelProvider : IModelProvider
{
    public const string DefaultEndpointUrl = "http://localhost:11434/v1";
    public const string DefaultModel = "llama3.2";
    public const string SchemaName = "serene_dialogue";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly ConcurrentDictionary<string, OpenAiResponseFormatMode> SharedFormatModeCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly HttpClient httpClient;
    private readonly bool ownsHttpClient;
    private readonly string rawEndpointUrl;
    private readonly Func<string?> apiKeyProvider;
    private readonly Func<string?> modelProvider;
    private readonly Func<int> defaultTimeoutMsProvider;
    private readonly Func<JObject> schemaProvider;
    private readonly ConcurrentDictionary<string, OpenAiResponseFormatMode> formatModeCache;
    private readonly Action<string> log;
    private int disposed;

    public OpenAiCompatibleModelProvider(
        string? endpointUrl = DefaultEndpointUrl,
        Func<string?>? apiKeyProvider = null,
        Func<string?>? modelProvider = null,
        HttpMessageHandler? messageHandler = null,
        Func<int>? defaultTimeoutMsProvider = null,
        Func<JObject>? schemaProvider = null,
        ConcurrentDictionary<string, OpenAiResponseFormatMode>? formatModeCache = null,
        Action<string>? log = null)
    {
        httpClient = messageHandler is null
            ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }, disposeHandler: true)
            : new HttpClient(messageHandler, disposeHandler: false);
        httpClient.Timeout = Timeout.InfiniteTimeSpan;
        ownsHttpClient = true;
        rawEndpointUrl = string.IsNullOrWhiteSpace(endpointUrl) ? DefaultEndpointUrl : endpointUrl.Trim();
        this.apiKeyProvider = apiKeyProvider ?? (() => null);
        this.modelProvider = modelProvider ?? (() => DefaultModel);
        this.defaultTimeoutMsProvider = defaultTimeoutMsProvider ?? (() => ModelGeneratePayload.DefaultTimeoutMs);
        this.schemaProvider = schemaProvider ?? DialogueOutputSchema.CreateSchema;
        this.formatModeCache = formatModeCache ?? SharedFormatModeCache;
        this.log = log ?? (_ => { });
    }

    public static Uri BuildChatCompletionsUri(Uri baseEndpointUri)
    {
        if (baseEndpointUri is null) throw new ArgumentNullException(nameof(baseEndpointUri));

        var builder = new UriBuilder(baseEndpointUri);
        string path = (builder.Path ?? string.Empty).TrimEnd('/');
        if (!path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            path = path + "/chat/completions";
        }
        builder.Path = path;
        return builder.Uri;
    }

    public static JObject? BuildRequestBody(
        string model,
        IReadOnlyList<ModelMessage>? messages,
        OpenAiResponseFormatMode formatMode,
        JObject? schema = null)
    {
        if (messages is null || messages.Count == 0)
            return null;

        var msgArray = new JArray();
        foreach (ModelMessage message in messages)
        {
            if (message is null || string.IsNullOrEmpty(message.Text))
                continue;

            string normalizedRole = (message.Role ?? string.Empty).Trim().ToLowerInvariant();
            string role = normalizedRole switch
            {
                ModelRoles.System => ModelRoles.System,
                ModelRoles.Assistant => ModelRoles.Assistant,
                _ => ModelRoles.User
            };

            msgArray.Add(new JObject
            {
                ["role"] = role,
                ["content"] = message.Text
            });
        }

        if (msgArray.Count == 0)
            return null;

        var body = new JObject
        {
            ["model"] = model,
            ["messages"] = msgArray
        };

        switch (formatMode)
        {
            case OpenAiResponseFormatMode.JsonSchema:
                body["response_format"] = new JObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JObject
                    {
                        ["name"] = SchemaName,
                        ["schema"] = (schema ?? DialogueOutputSchema.CreateSchema()).DeepClone()
                    }
                };
                break;

            case OpenAiResponseFormatMode.JsonObject:
                body["response_format"] = new JObject
                {
                    ["type"] = "json_object"
                };
                break;

            case OpenAiResponseFormatMode.None:
                break;
        }

        return body;
    }

    public async Task<ModelGenerateResultPayload> GenerateAsync(
        ModelGeneratePayload request,
        CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));

        AiEndpointValidationResult endpointValidation = AiEndpointValidator.Validate(rawEndpointUrl);
        if (!endpointValidation.IsValid || endpointValidation.Uri is null)
        {
            log($"OpenAI-compatible generate blocked: invalid endpoint ({endpointValidation.ErrorKind}).");
            return ErrorResult(
                ModelErrorCodes.ProviderError,
                "invalid_endpoint",
                "Configured endpoint URL is not allowed.");
        }

        string? configuredModel = modelProvider();
        string? model = string.IsNullOrWhiteSpace(configuredModel) ? null : configuredModel.Trim();
        if (model is null)
        {
            log("OpenAI-compatible generate skipped: missing model name.");
            return ErrorResult(
                ModelErrorCodes.ProviderError,
                "missing_model",
                "Model name is not configured.");
        }

        string? rawKey = apiKeyProvider();
        string? apiKey = string.IsNullOrWhiteSpace(rawKey) ? null : rawKey.Trim();
        if (apiKey is not null && GeminiModelProvider.ContainsHeaderControlChars(apiKey))
        {
            log("OpenAI-compatible generate skipped: invalid API key control characters.");
            return ErrorResult(
                ModelErrorCodes.AuthFailed,
                "invalid_api_key",
                "API key contains invalid characters.");
        }
        int timeoutMs = request.TimeoutMs is > 0 ? request.TimeoutMs.Value : ResolveDefaultTimeoutMs();

        Uri targetUri = BuildChatCompletionsUri(endpointValidation.Uri);
        string endpointCacheKey = BuildEndpointCacheKey(targetUri);
        string safeEndpointForLog = endpointCacheKey;

        OpenAiResponseFormatMode startMode = formatModeCache.TryGetValue(endpointCacheKey, out OpenAiResponseFormatMode remembered)
            ? remembered
            : OpenAiResponseFormatMode.JsonSchema;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);

        OpenAiResponseFormatMode currentMode = startMode;
        while (true)
        {
            JObject? requestBody = BuildRequestBody(model, request.Messages, currentMode, schemaProvider());
            if (requestBody is null)
            {
                return ErrorResult(
                    ModelErrorCodes.ProviderError,
                    "invalid_request",
                    "model.generate requires at least one message.");
            }

            string serializedBody = requestBody.ToString(Formatting.None);
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, targetUri)
            {
                Content = new StringContent(serializedBody, Utf8NoBom, "application/json")
            };
            if (apiKey is not null)
            {
                try
                {
                    httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                }
                catch (FormatException)
                {
                    log("OpenAI-compatible generate skipped: malformed API key header value.");
                    return ErrorResult(
                        ModelErrorCodes.AuthFailed,
                        "invalid_api_key",
                        "API key contains invalid characters.");
                }
            }

            try
            {
                log($"OpenAI-compatible request start: endpoint={safeEndpointForLog} model={model} format={currentMode} timeoutMs={timeoutMs}");
                using HttpResponseMessage response = await httpClient
                    .SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                    .ConfigureAwait(false);

                string responseBody = await GeminiModelProvider
                    .ReadBoundedStringAsync(response.Content, GeminiModelProvider.MaxResponseBytes, timeoutCts.Token)
                    .ConfigureAwait(false);

                int statusCode = (int)response.StatusCode;
                if (!response.IsSuccessStatusCode)
                {
                    if (ShouldFallbackResponseFormat(statusCode, currentMode, out OpenAiResponseFormatMode nextMode))
                    {
                        log($"OpenAI-compatible server rejected format={currentMode} with HTTP {statusCode}; retrying with format={nextMode}.");
                        currentMode = nextMode;
                        continue;
                    }

                    ModelError classified = ClassifyHttpError(statusCode, responseBody, response.ReasonPhrase, apiKey);
                    log($"OpenAI-compatible request error: endpoint={safeEndpointForLog} model={model} format={currentMode} code={classified.Code} providerCode={classified.ProviderCode}");
                    return new ModelGenerateResultPayload { Error = classified };
                }

                ModelGenerateResultPayload parsed = ParseSuccessResponse(statusCode, responseBody, apiKey);
                if (parsed.Error is null)
                {
                    formatModeCache[endpointCacheKey] = currentMode;
                    log($"OpenAI-compatible request succeeded: endpoint={safeEndpointForLog} model={model} format={currentMode}");
                }
                return parsed;
            }
            catch (InvalidDataException ex) when (string.Equals(ex.Message, "response_too_large", StringComparison.Ordinal))
            {
                log($"OpenAI-compatible response exceeded {GeminiModelProvider.MaxResponseBytes} bytes: model={model}");
                return ErrorResult(ModelErrorCodes.ProviderError, "response_too_large", "API response exceeded the maximum allowed size.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                log($"OpenAI-compatible request cancelled: model={model}");
                return ErrorResult(ModelErrorCodes.Cancelled, "cancelled", "Generation was cancelled.");
            }
            catch (OperationCanceledException)
            {
                log($"OpenAI-compatible request timed out: model={model} timeoutMs={timeoutMs}");
                return ErrorResult(ModelErrorCodes.Timeout, "timeout", $"Request timed out after {timeoutMs} ms.");
            }
            catch (HttpRequestException ex)
            {
                if (ex.StatusCode.HasValue)
                {
                    int statusCode = (int)ex.StatusCode.Value;
                    if (ShouldFallbackResponseFormat(statusCode, currentMode, out OpenAiResponseFormatMode nextMode))
                    {
                        log($"OpenAI-compatible server rejected format={currentMode} with HTTP {statusCode}; retrying with format={nextMode}.");
                        currentMode = nextMode;
                        continue;
                    }

                    ModelError classified = ClassifyHttpError(statusCode, null, ex.Message, apiKey);
                    log($"OpenAI-compatible HTTP exception: model={model} code={classified.Code} providerCode={classified.ProviderCode}");
                    return new ModelGenerateResultPayload { Error = classified };
                }

                string safeMessage = RedactApiKeyAndAuth(ex.Message, apiKey);
                log($"OpenAI-compatible network failure: endpoint={safeEndpointForLog} model={model} ({ex.GetType().Name})");
                return ErrorResult(ModelErrorCodes.Network, "connect_failed", safeMessage);
            }
            catch (IOException ex)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    log($"OpenAI-compatible request cancelled during IO: model={model}");
                    return ErrorResult(ModelErrorCodes.Cancelled, "cancelled", "Generation was cancelled.");
                }
                if (timeoutCts.IsCancellationRequested)
                {
                    log($"OpenAI-compatible request timed out during IO: model={model} timeoutMs={timeoutMs}");
                    return ErrorResult(ModelErrorCodes.Timeout, "timeout", $"Request timed out after {timeoutMs} ms.");
                }

                string safeMessage = RedactApiKeyAndAuth(ex.Message, apiKey);
                log($"OpenAI-compatible IO network failure: endpoint={safeEndpointForLog} model={model} ({ex.GetType().Name})");
                return ErrorResult(ModelErrorCodes.Network, "connect_failed", safeMessage);
            }
        }
    }

    public static bool ShouldFallbackResponseFormat(
        int statusCode,
        OpenAiResponseFormatMode currentMode,
        out OpenAiResponseFormatMode nextMode)
    {
        if (statusCode is 400 or 422)
        {
            if (currentMode == OpenAiResponseFormatMode.JsonSchema)
            {
                nextMode = OpenAiResponseFormatMode.JsonObject;
                return true;
            }
            if (currentMode == OpenAiResponseFormatMode.JsonObject)
            {
                nextMode = OpenAiResponseFormatMode.None;
                return true;
            }
        }

        nextMode = currentMode;
        return false;
    }

    // Classifies HTTP error responses into message-contract §5.6 error codes per U2 §3.
    public static ModelError ClassifyHttpError(
        int statusCode,
        string? responseBody,
        string? fallbackMessage,
        string? apiKeyToRedact = null)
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
                    rawCode = ReadStringToken(errorObj["code"]);
                    rawMessage = ReadOptionalStringToken(errorObj["message"]);
                }
                else if (root["error"] is JValue errorVal && errorVal.Type == JTokenType.String)
                {
                    rawMessage = (string?)errorVal;
                }
            }
            catch (JsonException)
            {
                // Non-JSON error body.
            }
        }

        string code;
        string providerCode;
        switch (statusCode)
        {
            case 401:
                code = ModelErrorCodes.AuthFailed;
                providerCode = "http_401";
                break;

            case 403:
                code = ModelErrorCodes.AuthFailed;
                providerCode = "http_403";
                break;

            case 429:
                code = ModelErrorCodes.RateLimited;
                providerCode = "http_429";
                break;

            case 404:
                code = ModelErrorCodes.ProviderError;
                providerCode = IsModelNotFoundError(rawCode, rawMessage, responseBody)
                    ? "model_not_found"
                    : "http_404";
                break;

            default:
                code = ModelErrorCodes.ProviderError;
                providerCode = $"http_{statusCode.ToString(CultureInfo.InvariantCulture)}";
                break;
        }

        string messageSource = !string.IsNullOrWhiteSpace(rawMessage)
            ? rawMessage!
            : !string.IsNullOrWhiteSpace(fallbackMessage)
                ? fallbackMessage!
                : $"OpenAI-compatible API error ({providerCode}).";

        return new ModelError
        {
            Code = code,
            ProviderCode = RedactApiKeyAndAuth(providerCode, apiKeyToRedact),
            Message = RedactApiKeyAndAuth(messageSource, apiKeyToRedact)
        };
    }

    public static string? ExtractOutputText(JObject root)
    {
        if (root is null) return null;

        if (root["choices"] is not JArray choices || choices.Count == 0)
            return null;

        foreach (JToken choiceToken in choices)
        {
            if (choiceToken is not JObject choice) continue;
            if (choice["message"] is not JObject message) continue;

            JToken? content = message["content"];
            if (content is JValue strVal && strVal.Type == JTokenType.String)
            {
                string? text = (string?)strVal;
                if (!string.IsNullOrEmpty(text))
                    return text;
            }
            else if (content is JArray parts)
            {
                var sb = new StringBuilder();
                foreach (JToken part in parts)
                {
                    if (part is JValue partStr && partStr.Type == JTokenType.String)
                    {
                        sb.Append((string?)partStr);
                    }
                    else if (part is JObject partObj &&
                             partObj["text"] is JValue textVal &&
                             textVal.Type == JTokenType.String)
                    {
                        sb.Append((string?)textVal);
                    }
                }
                if (sb.Length > 0)
                    return sb.ToString();
            }
        }

        return null;
    }

    private ModelGenerateResultPayload ParseSuccessResponse(int statusCode, string responseBody, string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            log($"OpenAI-compatible returned empty body (HTTP {statusCode}).");
            return ErrorResult(
                ModelErrorCodes.ProviderError,
                $"http_{statusCode}_empty_response",
                "API returned an empty response body.");
        }

        JObject root;
        try
        {
            root = JObject.Parse(responseBody);
        }
        catch (JsonException)
        {
            log($"OpenAI-compatible returned non-JSON body (HTTP {statusCode}).");
            return ErrorResult(
                ModelErrorCodes.ProviderError,
                $"http_{statusCode}_invalid_response",
                "API returned a non-JSON response.");
        }

        if (root["error"] is not null && root["error"]!.Type != JTokenType.Null)
        {
            ModelError classified = ClassifyHttpError(statusCode, responseBody, null, apiKey);
            log($"OpenAI-compatible 2xx payload carried error: code={classified.Code} providerCode={classified.ProviderCode}");
            return new ModelGenerateResultPayload { Error = classified };
        }

        string? extracted = ExtractOutputText(root);
        if (string.IsNullOrWhiteSpace(extracted))
        {
            log($"OpenAI-compatible response contained no output text (HTTP {statusCode}).");
            return ErrorResult(
                ModelErrorCodes.ProviderError,
                $"http_{statusCode}_empty_output",
                "API response contained no text output.");
        }

        return new ModelGenerateResultPayload { Text = extracted };
    }

    private static bool IsModelNotFoundError(string rawCode, string? rawMessage, string? responseBody)
    {
        if (rawCode.Contains("model_not_found", StringComparison.OrdinalIgnoreCase))
            return true;

        string haystack = !string.IsNullOrWhiteSpace(rawMessage) ? rawMessage! : (responseBody ?? string.Empty);
        return haystack.Contains("model", StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildEndpointCacheKey(Uri uri) =>
        uri.GetLeftPart(UriPartial.Path).TrimEnd('/');

    private static string RedactApiKeyAndAuth(string? text, string? apiKey)
    {
        string result = GeminiModelProvider.RedactSecret(text, apiKey);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            result = GeminiModelProvider.RedactSecret(result, "Bearer " + apiKey.Trim());
        }
        return result;
    }

    private static string ReadStringToken(JToken? token)
    {
        if (token is null || token.Type == JTokenType.Null) return string.Empty;
        string? raw = token.Type == JTokenType.String ? (string?)token : token.ToString();
        return raw?.Trim() ?? string.Empty;
    }

    private static string? ReadOptionalStringToken(JToken? token)
    {
        if (token is JValue val && val.Type == JTokenType.String)
            return (string?)val;
        return null;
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
