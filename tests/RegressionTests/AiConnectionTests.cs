using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Desktop;
using Serene.Shared.Contract;

// U2 headless regression tests:
// - Endpoint URL validation (https, localhost, loopback, Tailscale 100.64.0.0/10 & *.ts.net vs disallowed http)
// - DPAPI SecretsStore round trip, non-plaintext on disk, corrupted secrets.dat safety, key precedence, settings.json secret exclusion
// - OpenAiCompatibleModelProvider request mapping, optional Authorization header, 3-step response_format fallback & per-endpoint memory, §5.6 error table, secret redaction
// - Legacy Gemini env-var fallback when settings.json lacks "ai"
// - AgentCoordinator hot-swapping IModelProvider while a dialogue is in flight (finishes on old provider, disposes after idle)
// - A-6 AiConnectionTester (format OK / broken / error classifications) & S-3 display info
// Uses mocked HttpMessageHandler only — never performs real network calls.
[SupportedOSPlatform("windows")]
static class AiConnectionTests
{
    private const string FakeSecret = "unit-test-u2-secret-marker-91827-placeholder";

    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("u2 endpoint validator allows https, localhost, loopback, Tailscale 100.64/10 and *.ts.net, and rejects other http hosts", EndpointValidationAndSendGuard),
        ("u2 secrets store encrypts with DPAPI, keeps secrets out of settings.json, handles corrupt file and enforces key precedence", Sync(SecretsStoreAndSettingsRoundTrip)),
        ("u2 OpenAI-compatible provider falls back json_schema -> json_object -> none and remembers working mode per endpoint", OpenAiResponseFormatFallbackAndMemory),
        ("u2 OpenAI-compatible provider maps roles, omits Authorization without key, classifies §5.6 errors and redacts secrets", OpenAiErrorClassificationAuthAndRedaction),
        ("u2 missing ai section falls back to legacy environment-variable Gemini behavior", LegacyGeminiFallbackWhenAiSectionAbsent),
        ("u2 AgentCoordinator provider replacement completes in-flight turn on old provider before disposing and switches next turn", ProviderHotSwapPreservesInFlightTurn),
        ("u2 A-6 connection tester reports format OK/broken, actionable failure messages and S-3 display info", ConnectionTesterAndStatusDisplay),
        ("u2 AgentRuntime sets SERENE_GEMINI_TIMEOUT_MS on child ProcessStartInfo when ai.timeoutSeconds is set and leaves it unset when ai is absent", AgentProcessStartInfoTimeoutEnv),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 8000)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(20);
        }
    }

    static void Temporary(Action<string> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-u2-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    static async Task TemporaryAsync(Func<string, Task> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-u2-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { await action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, new UTF8Encoding(false), "application/json") };

    static string OpenAiSuccessBody(string assistantContent) => new JObject
    {
        ["id"] = "chatcmpl-test-001",
        ["object"] = "chat.completion",
        ["choices"] = new JArray
        {
            new JObject
            {
                ["index"] = 0,
                ["message"] = new JObject
                {
                    ["role"] = "assistant",
                    ["content"] = assistantContent
                },
                ["finish_reason"] = "stop"
            }
        }
    }.ToString(Formatting.None);

    static string StructuredReplyJson(string reply, string dominant = EmotionComponents.Joy, string intentName = IntentNames.Express) => new JObject
    {
        ["reply"] = reply,
        ["emotion"] = new JObject
        {
            ["components"] = new JObject
            {
                [EmotionComponents.Joy] = 0.8,
                [EmotionComponents.Sadness] = 0.0,
                [EmotionComponents.Anger] = 0.0,
                [EmotionComponents.Surprise] = 0.0,
                [EmotionComponents.Curiosity] = 0.2,
                [EmotionComponents.Boredom] = 0.0
            },
            ["dominant"] = dominant,
            ["mood"] = new JObject { ["valence"] = 0.5, ["arousal"] = 0.4 }
        },
        ["intent"] = new JObject { ["name"] = intentName }
    }.ToString(Formatting.None);

    sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>> handler;
        public int CallCount;

        public StubHttpHandler(Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            this.handler = handler;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref CallCount);
            string body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : string.Empty;
            return await handler(request, body, cancellationToken);
        }
    }

    sealed class MinimalRuntimeBridge : IRuntimeCommandBridge
    {
        public bool IsConnected => false;
        public StatePayload State => null;
        public event Action<bool> ConnectionChanged { add { } remove { } }
        public event Action<StatePayload> StateSnapshotReceived { add { } remove { } }
        public event Action<StatePayload> StateChangedReceived { add { } remove { } }
        public event Action<CommandResultPayload> CommandResultReceived { add { } remove { } }
        public Task<CommandResultPayload> SendCommandAsync(string verb, CharacterCommandArgs args, string decisionId = null,
            string correlationId = null, CancellationToken cancellationToken = default, string commandId = null) =>
            Task.FromResult(new CommandResultPayload { CommandId = commandId, Status = ResultStatus.Failed, Reason = ResultReasons.UnityUnavailable });
        public Task<bool> SendAgentStoppedAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    sealed class ControlledModelProvider : IModelProvider
    {
        private readonly Func<ModelGeneratePayload, CancellationToken, Task<ModelGenerateResultPayload>> onGenerate;
        private int disposed;

        public ControlledModelProvider(Func<ModelGeneratePayload, CancellationToken, Task<ModelGenerateResultPayload>> onGenerate)
        {
            this.onGenerate = onGenerate;
        }

        public bool IsDisposed => Volatile.Read(ref disposed) != 0;
        public int DisposeCount;
        public int CallCount;

        public Task<ModelGenerateResultPayload> GenerateAsync(ModelGeneratePayload request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref CallCount);
            return onGenerate(request, cancellationToken);
        }

        public void Dispose()
        {
            Interlocked.Increment(ref DisposeCount);
            Interlocked.Exchange(ref disposed, 1);
        }
    }

    static async Task EndpointValidationAndSendGuard()
    {
        string[] allowed =
        {
            "http://localhost",
            "http://localhost:11434/v1",
            "http://127.0.0.1",
            "http://127.0.0.1:11434/v1",
            "http://127.255.255.254:8080/v1",
            "http://[::1]",
            "http://[::1]:11434/v1",
            "http://100.64.0.1",
            "http://100.64.0.1:11434/v1",
            "http://100.127.255.254",
            "http://100.127.255.254:11434/v1",
            "http://x.y.ts.net",
            "http://my-pc.tailnet.ts.net:11434/v1",
            "https://example.com/v1",
            "https://api.openai.com/v1",
            "https://generativelanguage.googleapis.com/v1beta/interactions",
            "https://192.168.1.10/v1"
        };

        foreach (string url in allowed)
        {
            AiEndpointValidationResult res = AiEndpointValidator.Validate(url);
            Check(res.IsValid && res.Uri != null, $"Expected endpoint to be allowed: '{url}' (got {res.ErrorKind})");
        }

        string[] rejected =
        {
            null,
            "",
            "   ",
            "not-a-url",
            "ftp://localhost/v1",
            "http://100.63.255.255:11434/v1",
            "http://100.128.0.1",
            "http://100.128.0.1:11434/v1",
            "http://192.168.1.10",
            "http://192.168.1.10:11434/v1",
            "http://10.0.0.5:11434/v1",
            "http://example.com",
            "http://evil.ts.net.example.com",
            "http://ts.net",
            "http://.ts.net",
            "http://bad..ts.net",
            "http://user:pass@localhost:11434/v1",
            "http://[::ffff:192.168.1.10]:11434/v1"
        };

        foreach (string url in rejected)
        {
            AiEndpointValidationResult res = AiEndpointValidator.Validate(url);
            Check(!res.IsValid, $"Expected endpoint to be rejected: '{url}'");
        }

        // Send-time guard: disallowed http:// must fail BEFORE touching HttpMessageHandler.
        var req = new ModelGeneratePayload
        {
            Messages = new List<ModelMessage> { new() { Role = ModelRoles.User, Text = "hi" } },
            TimeoutMs = 3000
        };

        using var mustNotSend = new StubHttpHandler((_, _, _) => throw new Exception("HTTP must not be called for disallowed endpoint"));
        using (var openAi = new OpenAiCompatibleModelProvider(endpointUrl: "http://192.168.1.10:11434/v1", modelProvider: () => "llama3.2", messageHandler: mustNotSend))
        {
            ModelGenerateResultPayload res = await openAi.GenerateAsync(req);
            Check(res.Error?.Code == ModelErrorCodes.ProviderError && res.Error.ProviderCode == "invalid_endpoint");
            Check(mustNotSend.CallCount == 0, "OpenAI-compatible provider must block disallowed endpoint before HTTP send");
        }

        using (var gemini = new GeminiModelProvider(messageHandler: mustNotSend, apiKeyProvider: () => FakeSecret, endpointUrl: "http://example.com/v1"))
        {
            ModelGenerateResultPayload res = await gemini.GenerateAsync(req);
            Check(res.Error?.Code == ModelErrorCodes.ProviderError && res.Error.ProviderCode == "invalid_endpoint");
            Check(mustNotSend.CallCount == 0, "Gemini provider must block disallowed endpoint before HTTP send");
        }
    }

    static void SecretsStoreAndSettingsRoundTrip() => Temporary(dir =>
    {
        var secrets = new SecretsStore(dir);
        var settingsStore = new SettingsStore(dir);
        var logs = new List<string>();

        string prevEnvKey = Environment.GetEnvironmentVariable(GeminiModelProvider.ApiKeyEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(GeminiModelProvider.ApiKeyEnvironmentVariable, null);

            // 1. Missing secrets.dat -> NotFound, null key.
            SecretLoadResult empty = secrets.LoadAiApiKey(logs.Add);
            Check(empty.Status == SecretLoadStatus.NotFound && empty.AiApiKey == null);
            Check(secrets.ResolveApiKey(AiProviderIds.Gemini).Source == ApiKeySource.None);

            // 2. Save & reload via DPAPI; plaintext key must NEVER appear in secrets.dat or settings.json.
            secrets.SaveAiApiKey(FakeSecret, logs.Add);
            Check(File.Exists(secrets.SecretsPath), "secrets.dat must be created");
            byte[] rawCipher = File.ReadAllBytes(secrets.SecretsPath);
            string rawCipherAscii = Encoding.UTF8.GetString(rawCipher);
            Check(!rawCipherAscii.Contains(FakeSecret, StringComparison.Ordinal), "secrets.dat must not contain plaintext API key");
            Check(!rawCipherAscii.Contains("aiApiKey", StringComparison.Ordinal), "secrets.dat must not contain plaintext JSON keys");

            SecretLoadResult loaded = secrets.LoadAiApiKey(logs.Add);
            Check(loaded.Status == SecretLoadStatus.Loaded && loaded.AiApiKey == FakeSecret, "DPAPI round trip must restore exact API key");

            // Save AI settings alongside existing & unknown keys in settings.json; no key in settings.json.
            string settingsPath = Path.Combine(dir, "settings.json");
            File.WriteAllText(settingsPath, """{"personaId":"shino","futureFlag":true}""", new UTF8Encoding(false));
            settingsStore.SaveAiSettings(new AiConnectionSettings
            {
                Provider = AiProviderIds.OpenAiCompatible,
                Endpoint = "http://my-host.tailnet.ts.net:11434/v1",
                Model = "gemma3:4b",
                TimeoutSeconds = 45
            });
            string settingsText = File.ReadAllText(settingsPath, Encoding.UTF8);
            Check(!settingsText.Contains(FakeSecret, StringComparison.Ordinal), "settings.json must never contain API key");
            Check(!settingsText.Contains("apiKey", StringComparison.OrdinalIgnoreCase), "settings.json must never contain secret property names");

            AiConnectionSettings loadedAi = settingsStore.LoadAiSettings(logs.Add);
            Check(loadedAi != null);
            Check(loadedAi.Provider == AiProviderIds.OpenAiCompatible);
            Check(loadedAi.Endpoint == "http://my-host.tailnet.ts.net:11434/v1");
            Check(loadedAi.Model == "gemma3:4b");
            Check(loadedAi.TimeoutSeconds == 45);
            Check(settingsStore.LoadPersonaId() == "shino", "SaveAiSettings must preserve personaId");
            Check((bool)JObject.Parse(settingsText)["futureFlag"]! == true, "SaveAiSettings must preserve unknown keys");

            // 3. Key precedence: stored key > SERENE_GEMINI_API_KEY (Gemini only).
            const string envKey = "env-test-gemini-key-555";
            Environment.SetEnvironmentVariable(GeminiModelProvider.ApiKeyEnvironmentVariable, envKey);

            ResolvedApiKey geminiStored = secrets.ResolveApiKey(AiProviderIds.Gemini);
            Check(geminiStored.Source == ApiKeySource.Stored && geminiStored.Value == FakeSecret && !geminiStored.DecryptionFailed);

            ResolvedApiKey openAiStored = secrets.ResolveApiKey(AiProviderIds.OpenAiCompatible);
            Check(openAiStored.Source == ApiKeySource.Stored && openAiStored.Value == FakeSecret);

            // Clear stored key -> Gemini falls back to env var; OpenAI-compatible does NOT use SERENE_GEMINI_API_KEY.
            secrets.SaveAiApiKey(null);
            Check(!File.Exists(secrets.SecretsPath), "Clearing the only secret should remove secrets.dat");

            ResolvedApiKey geminiEnv = secrets.ResolveApiKey(AiProviderIds.Gemini);
            Check(geminiEnv.Source == ApiKeySource.Environment && geminiEnv.Value == envKey && !geminiEnv.DecryptionFailed);

            ResolvedApiKey openAiNoEnv = secrets.ResolveApiKey(AiProviderIds.OpenAiCompatible);
            Check(openAiNoEnv.Source == ApiKeySource.None && openAiNoEnv.Value == null, "OpenAI-compatible must not read SERENE_GEMINI_API_KEY");

            // 4. Corrupt secrets.dat must NOT throw; returns Corrupted & null, sets DecryptionFailed.
            File.WriteAllBytes(secrets.SecretsPath, Encoding.UTF8.GetBytes("not-valid-dpapi-ciphertext"));
            logs.Clear();
            SecretLoadResult corrupt = secrets.LoadAiApiKey(logs.Add);
            Check(corrupt.Status == SecretLoadStatus.Corrupted && corrupt.AiApiKey == null, "Corrupt secrets.dat must safely return Corrupted/null");
            Check(logs.Count > 0, "Corrupt secrets.dat should be logged");

            ResolvedApiKey corruptOpenAi = secrets.ResolveApiKey(AiProviderIds.OpenAiCompatible);
            Check(corruptOpenAi.DecryptionFailed && corruptOpenAi.Value == null && corruptOpenAi.Source == ApiKeySource.None);

            // With Gemini env var still present, Gemini falls back to env var while flagging DecryptionFailed so S-6 can warn.
            ResolvedApiKey corruptGemini = secrets.ResolveApiKey(AiProviderIds.Gemini);
            Check(corruptGemini.DecryptionFailed && corruptGemini.Source == ApiKeySource.Environment && corruptGemini.Value == envKey);
        }
        finally
        {
            Environment.SetEnvironmentVariable(GeminiModelProvider.ApiKeyEnvironmentVariable, prevEnvKey);
        }
    });

    static async Task OpenAiResponseFormatFallbackAndMemory()
    {
        var req = new ModelGeneratePayload
        {
            Messages = new List<ModelMessage>
            {
                new() { Role = ModelRoles.System, Text = "システム" },
                new() { Role = ModelRoles.User, Text = "こんにちは" }
            },
            TimeoutMs = 5000
        };
        string validReply = StructuredReplyJson("こんにちは！");

        // Case 1: json_schema -> 400, json_object -> 200. Second turn starts directly at json_object (1 call).
        var seenTypes1 = new List<string>();
        var cache1 = new ConcurrentDictionary<string, OpenAiResponseFormatMode>(StringComparer.OrdinalIgnoreCase);
        var logs1 = new List<string>();
        using (var handler = new StubHttpHandler((_, body, _) =>
        {
            JObject parsed = JObject.Parse(body);
            string rfType = (string)parsed["response_format"]?["type"] ?? "none";
            seenTypes1.Add(rfType);
            if (rfType == "json_schema")
            {
                Check((string)parsed["response_format"]["json_schema"]["name"] == "serene_dialogue");
                Check(parsed["response_format"]["json_schema"]["schema"] is JObject);
                return Task.FromResult(JsonResponse(HttpStatusCode.BadRequest, """{"error":{"message":"json_schema not supported"}}"""));
            }
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, OpenAiSuccessBody(validReply)));
        }))
        using (var provider = new OpenAiCompatibleModelProvider(
            endpointUrl: "http://localhost:11434/v1",
            modelProvider: () => "gemma3",
            messageHandler: handler,
            formatModeCache: cache1,
            log: logs1.Add))
        {
            ModelGenerateResultPayload first = await provider.GenerateAsync(req);
            Check(first.Error == null && first.Text == validReply);
            Check(seenTypes1.SequenceEqual(new[] { "json_schema", "json_object" }),
                "Expected json_schema -> json_object fallback, got: " + string.Join(",", seenTypes1));
            Check(logs1.Any(l => l.Contains("JsonObject", StringComparison.Ordinal)), "Succeeded format mode must be logged");

            seenTypes1.Clear();
            ModelGenerateResultPayload second = await provider.GenerateAsync(req);
            Check(second.Error == null && second.Text == validReply);
            Check(seenTypes1.SequenceEqual(new[] { "json_object" }),
                "Second call must remember json_object without retrying json_schema, got: " + string.Join(",", seenTypes1));
        }

        // Case 2: json_schema -> 400, json_object -> 400 (like LM Studio #173), none -> 200. Second turn starts directly at none.
        var seenTypes2 = new List<string>();
        var cache2 = new ConcurrentDictionary<string, OpenAiResponseFormatMode>(StringComparer.OrdinalIgnoreCase);
        using (var handler = new StubHttpHandler((_, body, _) =>
        {
            JObject parsed = JObject.Parse(body);
            string rfType = parsed.ContainsKey("response_format") ? (string)parsed["response_format"]?["type"] : "none";
            seenTypes2.Add(rfType);
            if (rfType != "none")
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.BadRequest, """{"error":{"message":"unsupported response_format"}}"""));
            }
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, OpenAiSuccessBody(validReply)));
        }))
        using (var provider = new OpenAiCompatibleModelProvider(
            endpointUrl: "http://my-pc.tailnet.ts.net:1234/v1",
            modelProvider: () => "local-model",
            messageHandler: handler,
            formatModeCache: cache2))
        {
            ModelGenerateResultPayload first = await provider.GenerateAsync(req);
            Check(first.Error == null && first.Text == validReply);
            Check(seenTypes2.SequenceEqual(new[] { "json_schema", "json_object", "none" }),
                "Expected json_schema -> json_object -> none fallback, got: " + string.Join(",", seenTypes2));

            seenTypes2.Clear();
            ModelGenerateResultPayload second = await provider.GenerateAsync(req);
            Check(second.Error == null && second.Text == validReply);
            Check(seenTypes2.SequenceEqual(new[] { "none" }),
                "Second call must remember none mode directly, got: " + string.Join(",", seenTypes2));
        }
    }

    static async Task OpenAiErrorClassificationAuthAndRedaction()
    {
        var req = new ModelGeneratePayload
        {
            Messages = new List<ModelMessage>
            {
                new() { Role = ModelRoles.System, Text = "sys" },
                new() { Role = ModelRoles.User, Text = "u1" },
                new() { Role = ModelRoles.Assistant, Text = "a1" },
                new() { Role = ModelRoles.User, Text = "u2" }
            },
            TimeoutMs = 5000
        };

        // 1. No API key -> Authorization header MUST NOT be attached; URI ends with /chat/completions; roles preserved.
        Uri capturedUri = null;
        bool hadAuthHeader = true;
        JObject capturedBody = null;
        var cache = new ConcurrentDictionary<string, OpenAiResponseFormatMode>(StringComparer.OrdinalIgnoreCase);

        using (var handler = new StubHttpHandler((httpReq, body, _) =>
        {
            capturedUri = httpReq.RequestUri;
            hadAuthHeader = httpReq.Headers.Authorization != null || httpReq.Headers.Contains("Authorization");
            capturedBody = JObject.Parse(body);
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, OpenAiSuccessBody(StructuredReplyJson("ok"))));
        }))
        using (var provider = new OpenAiCompatibleModelProvider(
            endpointUrl: "http://localhost:11434/v1/",
            apiKeyProvider: () => null,
            modelProvider: () => "llama3.2",
            messageHandler: handler,
            formatModeCache: cache))
        {
            ModelGenerateResultPayload res = await provider.GenerateAsync(req);
            Check(res.Error == null);
            Check(capturedUri?.ToString() == "http://localhost:11434/v1/chat/completions", "Unexpected target URI: " + capturedUri);
            Check(!hadAuthHeader, "Authorization header must not be sent when API key is absent");
            JArray msgs = (JArray)capturedBody["messages"];
            Check(msgs.Count == 4);
            Check((string)msgs[0]["role"] == "system" && (string)msgs[0]["content"] == "sys");
            Check((string)msgs[1]["role"] == "user" && (string)msgs[1]["content"] == "u1");
            Check((string)msgs[2]["role"] == "assistant" && (string)msgs[2]["content"] == "a1");
            Check((string)msgs[3]["role"] == "user" && (string)msgs[3]["content"] == "u2");
        }

        // 2. With API key -> Authorization: Bearer <key> IS attached.
        string capturedAuth = null;
        using (var handler = new StubHttpHandler((httpReq, _, _) =>
        {
            capturedAuth = httpReq.Headers.Authorization?.ToString();
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, OpenAiSuccessBody(StructuredReplyJson("ok"))));
        }))
        using (var provider = new OpenAiCompatibleModelProvider(
            endpointUrl: "https://api.example.com/v1",
            apiKeyProvider: () => FakeSecret,
            modelProvider: () => "gpt-test",
            messageHandler: handler,
            formatModeCache: new ConcurrentDictionary<string, OpenAiResponseFormatMode>(StringComparer.OrdinalIgnoreCase)))
        {
            ModelGenerateResultPayload res = await provider.GenerateAsync(req);
            Check(res.Error == null);
            Check(capturedAuth == "Bearer " + FakeSecret, "Expected Bearer Authorization header");
        }

        // 3. Error classification table (U2 §3) + secret redaction.
        var logs = new ConcurrentQueue<string>();
        var cases = new (HttpStatusCode Status, string Body, string ExpectedCode, string ExpectedProviderCode)[]
        {
            (HttpStatusCode.Unauthorized, $$$"""{"error":{"message":"Invalid key {{{FakeSecret}}}"}}""", ModelErrorCodes.AuthFailed, "http_401"),
            (HttpStatusCode.Forbidden, """{"error":{"message":"Forbidden"}}""", ModelErrorCodes.AuthFailed, "http_403"),
            ((HttpStatusCode)429, """{"error":{"message":"Rate limit exceeded"}}""", ModelErrorCodes.RateLimited, "http_429"),
            (HttpStatusCode.NotFound, """{"error":{"code":"model_not_found","message":"The model 'nope' does not exist"}}""", ModelErrorCodes.ProviderError, "model_not_found"),
            (HttpStatusCode.NotFound, """{"error":"model 'nope' not found"}""", ModelErrorCodes.ProviderError, "model_not_found"),
            (HttpStatusCode.InternalServerError, """{"error":{"message":"Server error"}}""", ModelErrorCodes.ProviderError, "http_500"),
            (HttpStatusCode.ServiceUnavailable, "Service Unavailable", ModelErrorCodes.ProviderError, "http_503"),
        };

        foreach (var c in cases)
        {
            using var handler = new StubHttpHandler((_, _, _) => Task.FromResult(JsonResponse(c.Status, c.Body)));
            using var provider = new OpenAiCompatibleModelProvider(
                endpointUrl: "https://api.example.com/v1",
                apiKeyProvider: () => FakeSecret,
                modelProvider: () => "test-model",
                messageHandler: handler,
                formatModeCache: new ConcurrentDictionary<string, OpenAiResponseFormatMode>(StringComparer.OrdinalIgnoreCase),
                log: logs.Enqueue);

            ModelGenerateResultPayload res = await provider.GenerateAsync(req);
            Check(res.Error != null, $"Expected error for {(int)c.Status}");
            Check(res.Error.Code == c.ExpectedCode, $"HTTP {(int)c.Status}: expected {c.ExpectedCode}, got {res.Error.Code}");
            Check(res.Error.ProviderCode == c.ExpectedProviderCode, $"HTTP {(int)c.Status}: expected providerCode {c.ExpectedProviderCode}, got {res.Error.ProviderCode}");
            Check(!(res.Error.Message ?? string.Empty).Contains(FakeSecret, StringComparison.Ordinal), "Error message leaked API key");
        }

        // Network failure -> network / connect_failed + redaction.
        using (var netHandler = new StubHttpHandler((_, _, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException($"Connection refused for Bearer {FakeSecret}"))))
        using (var provider = new OpenAiCompatibleModelProvider(
            endpointUrl: "http://100.64.0.10:11434/v1",
            apiKeyProvider: () => FakeSecret,
            modelProvider: () => "llama3.2",
            messageHandler: netHandler,
            formatModeCache: new ConcurrentDictionary<string, OpenAiResponseFormatMode>(StringComparer.OrdinalIgnoreCase),
            log: logs.Enqueue))
        {
            ModelGenerateResultPayload res = await provider.GenerateAsync(req);
            Check(res.Error?.Code == ModelErrorCodes.Network && res.Error.ProviderCode == "connect_failed");
            Check(!(res.Error.Message ?? string.Empty).Contains(FakeSecret, StringComparison.Ordinal), "Network error leaked API key");
        }

        // Timeout -> timeout / timeout.
        using (var slowHandler = new StubHttpHandler(async (_, _, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return JsonResponse(HttpStatusCode.OK, OpenAiSuccessBody("{}"));
        }))
        using (var provider = new OpenAiCompatibleModelProvider(
            endpointUrl: "http://localhost:11434/v1",
            modelProvider: () => "llama3.2",
            messageHandler: slowHandler,
            formatModeCache: new ConcurrentDictionary<string, OpenAiResponseFormatMode>(StringComparer.OrdinalIgnoreCase),
            log: logs.Enqueue))
        {
            ModelGenerateResultPayload res = await provider.GenerateAsync(new ModelGeneratePayload
            {
                Messages = req.Messages,
                TimeoutMs = 80
            });
            Check(res.Error?.Code == ModelErrorCodes.Timeout && res.Error.ProviderCode == "timeout");
        }

        foreach (string line in logs)
        {
            Check(!line.Contains(FakeSecret, StringComparison.Ordinal), "Log leaked API key: " + line);
            Check(!line.Contains("Authorization", StringComparison.OrdinalIgnoreCase), "Log mentioned Authorization header: " + line);
        }
    }

    static Task LegacyGeminiFallbackWhenAiSectionAbsent() => TemporaryAsync(async dir =>
    {
        string prevKey = Environment.GetEnvironmentVariable(GeminiModelProvider.ApiKeyEnvironmentVariable);
        string prevModel = Environment.GetEnvironmentVariable(GeminiModelProvider.ModelEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(GeminiModelProvider.ApiKeyEnvironmentVariable, FakeSecret);
            Environment.SetEnvironmentVariable(GeminiModelProvider.ModelEnvironmentVariable, "gemini-legacy-env-model");

            var settingsStore = new SettingsStore(dir);
            var secretsStore = new SecretsStore(dir);

            // settings.json without "ai" -> LoadAiSettings returns null.
            File.WriteAllText(Path.Combine(dir, "settings.json"), """{"personaId":"mogana"}""", new UTF8Encoding(false));
            Check(settingsStore.LoadAiSettings() == null, "Absent 'ai' section must load as null");

            string capturedKey = null;
            string capturedModel = null;
            Uri capturedUri = null;
            string geminiOkBody = new JObject
            {
                ["steps"] = new JArray
                {
                    new JObject
                    {
                        ["type"] = "model_output",
                        ["content"] = new JArray { new JObject { ["type"] = "text", ["text"] = StructuredReplyJson("環境変数で動いたよ") } }
                    }
                }
            }.ToString(Formatting.None);

            using var handler = new StubHttpHandler((httpReq, body, _) =>
            {
                capturedUri = httpReq.RequestUri;
                capturedKey = httpReq.Headers.TryGetValues(GeminiModelProvider.ApiKeyHeaderName, out var vals) ? vals.Single() : null;
                capturedModel = (string)JObject.Parse(body)["model"];
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, geminiOkBody));
            });

            using IModelProvider provider = ModelProviderFactory.CreateFromSettings(
                settingsStore.LoadAiSettings(),
                secretsStore,
                messageHandler: handler);

            Check(provider is RetryingModelProvider { Inner: GeminiModelProvider }, "Missing 'ai' section must create GeminiModelProvider (with the busy-service retry)");
            ModelGenerateResultPayload result = await provider.GenerateAsync(new ModelGeneratePayload
            {
                Messages = new List<ModelMessage> { new() { Role = ModelRoles.User, Text = "テスト" } },
                TimeoutMs = 5000
            });
            Check(result.Error == null && result.Text != null);
            Check(capturedUri?.ToString() == GeminiModelProvider.DefaultEndpointUrl);
            Check(capturedKey == FakeSecret, "Legacy mode must read SERENE_GEMINI_API_KEY");
            Check(capturedModel == "gemini-legacy-env-model", "Legacy mode must read SERENE_GEMINI_MODEL");

            // Now save Gemini settings & encrypted key, clear env var -> still works without env var.
            secretsStore.SaveAiApiKey("stored-gemini-key-001");
            settingsStore.SaveAiSettings(new AiConnectionSettings { Provider = AiProviderIds.Gemini, TimeoutSeconds = 30 });
            Environment.SetEnvironmentVariable(GeminiModelProvider.ApiKeyEnvironmentVariable, null);

            using IModelProvider savedProvider = ModelProviderFactory.CreateFromSettings(
                settingsStore.LoadAiSettings(),
                secretsStore,
                messageHandler: handler);
            ModelGenerateResultPayload savedResult = await savedProvider.GenerateAsync(new ModelGeneratePayload
            {
                Messages = new List<ModelMessage> { new() { Role = ModelRoles.User, Text = "保存キーテスト" } },
                TimeoutMs = 5000
            });
            Check(savedResult.Error == null);
            Check(capturedKey == "stored-gemini-key-001", "Stored DPAPI key must work after env var is cleared");
        }
        finally
        {
            Environment.SetEnvironmentVariable(GeminiModelProvider.ApiKeyEnvironmentVariable, prevKey);
            Environment.SetEnvironmentVariable(GeminiModelProvider.ModelEnvironmentVariable, prevModel);
        }
    });

    static Task ProviderHotSwapPreservesInFlightTurn() => TemporaryAsync(async dir =>
    {
        var bridge = new MinimalRuntimeBridge();
        var personas = new PersonaStore(dir);

        var firstTurnStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstTurn = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var providerA = new ControlledModelProvider(async (_, ct) =>
        {
            firstTurnStarted.TrySetResult(true);
            await releaseFirstTurn.Task.WaitAsync(ct);
            return new ModelGenerateResultPayload { Text = StructuredReplyJson("古い Provider A からの返事") };
        });

        var providerB = new ControlledModelProvider((_, _) =>
            Task.FromResult(new ModelGenerateResultPayload { Text = StructuredReplyJson("新しい Provider B からの返事") }));

        using var coordinator = new AgentCoordinator(
            bridge,
            new PermissionManager(),
            personas,
            modelProvider: providerA,
            ownsModelProvider: true);
        await using var runtime = new AgentRuntime(
            coordinator,
            inProcess: true,
            responderFactory: () => new LlmDialogueResponder());

        runtime.Start();
        await WaitUntil(() => runtime.IsReady, "runtime ready for provider swap test");

        // Start turn 1 on Provider A and wait until Provider A is actively generating.
        Task<DialogueReplyPayload> turn1Task = runtime.SendUserMessageAsync("1回目の発言");
        await firstTurnStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Hot-swap to Provider B while turn 1 is still waiting for a reply.
        coordinator.ReplaceModelProvider(providerB, ownsProvider: true);

        // Provider A must NOT be disposed yet while turn 1 is still running.
        Check(!providerA.IsDisposed, "Old provider must not be disposed while an in-flight turn is using it");
        Check(providerB.CallCount == 0, "New provider must not be called for the already in-flight turn");

        // Release turn 1 -> must complete with Provider A's reply, then dispose Provider A once idle.
        releaseFirstTurn.TrySetResult(true);
        DialogueReplyPayload reply1 = await turn1Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(reply1.Text == "古い Provider A からの返事", $"In-flight turn must finish with Provider A, got '{reply1.Text}'");

        await WaitUntil(() => providerA.IsDisposed, "old provider disposed after in-flight turn completed");
        Check(providerA.DisposeCount == 1, $"Old provider should be disposed once, got {providerA.DisposeCount}");

        // Next conversation turn must use Provider B without restarting AgentRuntime.
        DialogueReplyPayload reply2 = await runtime.SendUserMessageAsync("2回目の発言").WaitAsync(TimeSpan.FromSeconds(5));
        Check(reply2.Text == "新しい Provider B からの返事", $"Next turn must use Provider B, got '{reply2.Text}'");
        Check(providerA.CallCount == 1 && providerB.CallCount == 1);
    });

    static async Task ConnectionTesterAndStatusDisplay()
    {
        SettingsStrings s = SettingsStrings.Default;

        // 1. Format OK (structured JSON parsed cleanly by ParseDecision).
        using (var okHandler = new StubHttpHandler((_, _, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, OpenAiSuccessBody(StructuredReplyJson("こんにちは！"))))))
        {
            AiConnectionTestResult res = await AiConnectionTester.TestAsync(
                new AiConnectionSettings
                {
                    Provider = AiProviderIds.OpenAiCompatible,
                    Endpoint = "http://localhost:11434/v1",
                    Model = "gemma3",
                    TimeoutSeconds = 10
                },
                apiKey: null,
                strings: s,
                messageHandler: okHandler,
                openAiFormatCache: new ConcurrentDictionary<string, OpenAiResponseFormatMode>(StringComparer.OrdinalIgnoreCase));

            Check(res.Succeeded && res.FormatOk, "Expected Succeeded and FormatOk");
            Check(res.Message.Contains("返事の形 OK", StringComparison.Ordinal), "Expected '返事の形 OK', got: " + res.Message);
        }

        // 2. Broken JSON (plain text response) -> Succeeded=true, FormatOk=false, '返事の形が崩れています'.
        using (var brokenHandler = new StubHttpHandler((_, _, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, OpenAiSuccessBody("普通の文章だけでJSONではありません")))))
        {
            AiConnectionTestResult res = await AiConnectionTester.TestAsync(
                new AiConnectionSettings
                {
                    Provider = AiProviderIds.OpenAiCompatible,
                    Endpoint = "http://localhost:11434/v1",
                    Model = "tiny-model",
                    TimeoutSeconds = 10
                },
                apiKey: null,
                strings: s,
                messageHandler: brokenHandler,
                openAiFormatCache: new ConcurrentDictionary<string, OpenAiResponseFormatMode>(StringComparer.OrdinalIgnoreCase));

            Check(res.Succeeded && !res.FormatOk, "Expected Succeeded=true and FormatOk=false");
            Check(res.Message.Contains("返事の形が崩れています", StringComparison.Ordinal), "Expected broken format notice, got: " + res.Message);
        }

        // 3. Failure messages distinguish wrong key (auth_failed), unreachable host (network) and missing model (model_not_found).
        using (var authFail = new StubHttpHandler((_, _, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.Unauthorized, """{"error":{"message":"invalid api key"}}"""))))
        {
            AiConnectionTestResult res = await AiConnectionTester.TestAsync(
                new AiConnectionSettings { Provider = AiProviderIds.OpenAiCompatible, Endpoint = "https://api.example.com/v1", Model = "m" },
                apiKey: "wrong", strings: s, messageHandler: authFail,
                openAiFormatCache: new ConcurrentDictionary<string, OpenAiResponseFormatMode>(StringComparer.OrdinalIgnoreCase));
            Check(!res.Succeeded && res.ErrorCode == ModelErrorCodes.AuthFailed && res.Message.Contains("auth_failed", StringComparison.Ordinal));
        }

        using (var netFail = new StubHttpHandler((_, _, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("No such host"))))
        {
            AiConnectionTestResult res = await AiConnectionTester.TestAsync(
                new AiConnectionSettings { Provider = AiProviderIds.OpenAiCompatible, Endpoint = "http://x.y.ts.net:11434/v1", Model = "m" },
                apiKey: null, strings: s, messageHandler: netFail,
                openAiFormatCache: new ConcurrentDictionary<string, OpenAiResponseFormatMode>(StringComparer.OrdinalIgnoreCase));
            Check(!res.Succeeded && res.ErrorCode == ModelErrorCodes.Network && res.Message.Contains("network", StringComparison.Ordinal));
        }

        using (var notFound = new StubHttpHandler((_, _, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.NotFound, """{"error":"model 'unknown' not found"}"""))))
        {
            AiConnectionTestResult res = await AiConnectionTester.TestAsync(
                new AiConnectionSettings { Provider = AiProviderIds.OpenAiCompatible, Endpoint = "http://localhost:11434/v1", Model = "unknown" },
                apiKey: null, strings: s, messageHandler: notFound,
                openAiFormatCache: new ConcurrentDictionary<string, OpenAiResponseFormatMode>(StringComparer.OrdinalIgnoreCase));
            Check(!res.Succeeded && res.ErrorCode == ModelErrorCodes.ProviderError && res.ProviderCode == "model_not_found");
            Check(res.Message.Contains("model_not_found", StringComparison.Ordinal));
        }

        // 4. S-3 display info & ChatStrings auth error wording.
        ActiveAiDisplayInfo openAiDisplay = ModelProviderFactory.ResolveDisplayInfo(
            new AiConnectionSettings { Provider = AiProviderIds.OpenAiCompatible, Model = "gemma3:4b" }, s);
        StatusRowPresentation s3OpenAi = SettingsStatusFormatter.FormatAiConnection(openAiDisplay.ProviderDisplayName, openAiDisplay.ModelName, false, s);
        Check(s3OpenAi == new StatusRowPresentation("OpenAI 互換 / gemma3:4b", StatusTone.Ok));

        Check(ChatStrings.Default.ErrorAuthFailed.Contains("AI の接続", StringComparison.Ordinal),
            "ChatStrings.ErrorAuthFailed must direct user to Settings -> AI の接続");
    }

    static Task AgentProcessStartInfoTimeoutEnv() => TemporaryAsync(async dir =>
    {
        string envVar = LlmDialogueResponder.TimeoutEnvironmentVariable;
        string prevEnv = Environment.GetEnvironmentVariable(envVar);
        string fakeAgentExe = Path.Combine(dir, "Serene.Agent.exe");

        try
        {
            Environment.SetEnvironmentVariable(envVar, null);

            // 1. When settings.json has no "ai" section -> ResolveChildTimeoutMs is null and env var is not added.
            var store = new SettingsStore(dir);
            AiConnectionSettings absentAi = store.LoadAiSettings();
            Check(absentAi == null);
            int? absentTimeoutMs = AgentRuntime.ResolveChildTimeoutMs(absentAi);
            Check(absentTimeoutMs == null, "Absent ai section must yield null child timeout");

            ProcessStartInfo psiAbsent = AgentRuntime.BuildAgentProcessStartInfo(fakeAgentExe, "test-pipe-1", absentTimeoutMs);
            Check(!psiAbsent.Environment.ContainsKey(envVar),
                "SERENE_GEMINI_TIMEOUT_MS must not be added when ai section is absent");
            Check(psiAbsent.ArgumentList.SequenceEqual(new[] { "--pipe", "test-pipe-1" }));

            // 2. When ai.timeoutSeconds is set (e.g. 90s) -> child ProcessStartInfo gets 90000 ms; parent env stays untouched.
            store.SaveAiSettings(new AiConnectionSettings
            {
                Provider = AiProviderIds.OpenAiCompatible,
                Endpoint = "http://localhost:11434/v1",
                Model = "gemma3",
                TimeoutSeconds = 90
            });
            AiConnectionSettings loadedAi = store.LoadAiSettings();
            int? configuredTimeoutMs = AgentRuntime.ResolveChildTimeoutMs(loadedAi);
            Check(configuredTimeoutMs == 90000, $"Expected 90000 ms, got {configuredTimeoutMs}");

            ProcessStartInfo psiConfigured = AgentRuntime.BuildAgentProcessStartInfo(fakeAgentExe, "test-pipe-2", configuredTimeoutMs);
            Check(psiConfigured.Environment.TryGetValue(envVar, out string childVal) && childVal == "90000",
                $"Expected child {envVar}='90000', got '{childVal}'");
            Check(Environment.GetEnvironmentVariable(envVar) == null,
                "Host process environment variable must not be modified");

            // 3. Parent env var is preserved when ai is absent, and overridden only in child ProcessStartInfo when ai is present.
            Environment.SetEnvironmentVariable(envVar, "120000");
            ProcessStartInfo psiInherit = AgentRuntime.BuildAgentProcessStartInfo(fakeAgentExe, "test-pipe-3", AgentRuntime.ResolveChildTimeoutMs(null));
            Check(psiInherit.Environment.TryGetValue(envVar, out string inheritedVal) && inheritedVal == "120000",
                "Absent ai section should leave inherited parent env var intact");

            ProcessStartInfo psiOverride = AgentRuntime.BuildAgentProcessStartInfo(
                fakeAgentExe,
                "test-pipe-4",
                AgentRuntime.ResolveChildTimeoutMs(new AiConnectionSettings { TimeoutSeconds = 30 }));
            Check(psiOverride.Environment.TryGetValue(envVar, out string overriddenVal) && overriddenVal == "30000",
                $"Expected child {envVar}='30000', got '{overriddenVal}'");
            Check(Environment.GetEnvironmentVariable(envVar) == "120000",
                "Host process environment variable must remain unchanged after building child ProcessStartInfo");

            // 4. Providers honor request.TimeoutMs directly (no heuristic ignoring request.TimeoutMs).
            var secrets = new SecretsStore(dir);
            using var slowHandler = new StubHttpHandler(async (_, _, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return JsonResponse(HttpStatusCode.OK, OpenAiSuccessBody("{}"));
            });
            using IModelProvider openAi = ModelProviderFactory.CreateFromSettings(loadedAi, secrets, messageHandler: slowHandler);
            ModelGenerateResultPayload res = await openAi.GenerateAsync(new ModelGeneratePayload
            {
                Messages = new List<ModelMessage> { new() { Role = ModelRoles.User, Text = "timeout check" } },
                TimeoutMs = 80
            });
            Check(res.Error?.Code == ModelErrorCodes.Timeout, $"Expected timeout honoring request.TimeoutMs=80, got {res.Error?.Code}");
        }
        finally
        {
            Environment.SetEnvironmentVariable(envVar, prevEnv);
        }
    });
}
