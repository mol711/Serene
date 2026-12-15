using System.Net;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Desktop;
using Serene.Shared.Contract;

// 2026-12-15: chat replies retry a busy AI service (429 rate limit, 503) within the request's own timeout
// (Services/RetryingModelProvider.cs), and the persona page opens the persona's memory folder (kb).
// No real network: fake providers and a stub HttpMessageHandler only.
[SupportedOSPlatform("windows")]
static class BusyRetryTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("busy retry: only rate_limited and 503 are retried; quota, auth, timeout and other errors are not", Sync(RetryableErrorTable)),
        ("busy retry: 429 then success waits 1 s once and returns the reply", RateLimitThenSuccess),
        ("busy retry: 503 every time stops after 2 retries (1 s, 2 s) and returns the last error", ServiceUnavailableGivesUpAfterTwoRetries),
        ("busy retry: every try shares the request timeout and no try starts with less than 3 s left", RetriesStayInsideTheTimeout),
        ("busy retry: cancelling during the wait returns cancelled without another try", CancelDuringWait),
        ("busy retry: factory wraps Gemini and OpenAI-compatible chat providers, not CLI or the connection test; real 503 then 200", FactoryWrapsHttpProviders),
        ("persona memory folder is <persona>\\kb and its button strings are in Settings.ja.json", Sync(MemoryFolderPathAndStrings)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };

    static void Check(bool condition, string message = "Assertion failed")
    {
        if (!condition) throw new Exception(message);
    }

    static ModelError Error(string code, string providerCode) => new() { Code = code, ProviderCode = providerCode, Message = "x" };

    static ModelGeneratePayload Request(int? timeoutMs) => new()
    {
        Messages = new List<ModelMessage> { new() { Role = ModelRoles.User, Text = "こんにちは" } },
        TimeoutMs = timeoutMs
    };

    // Returns the queued results in order and records the timeoutMs each try was given.
    sealed class FakeProvider : IModelProvider
    {
        private readonly Queue<ModelGenerateResultPayload> results;
        public readonly List<int?> TimeoutsSeen = new();
        public bool Disposed;
        public FakeProvider(params ModelGenerateResultPayload[] results) => this.results = new Queue<ModelGenerateResultPayload>(results);
        public Task<ModelGenerateResultPayload> GenerateAsync(ModelGeneratePayload request, CancellationToken cancellationToken = default)
        {
            TimeoutsSeen.Add(request.TimeoutMs);
            return Task.FromResult(results.Count > 1 ? results.Dequeue() : results.Peek());
        }
        public void Dispose() => Disposed = true;
    }

    static ModelGenerateResultPayload Fail(string code, string providerCode) => new() { Error = Error(code, providerCode) };
    static ModelGenerateResultPayload Ok(string text) => new() { Text = text };

    static void RetryableErrorTable()
    {
        Check(RetryingModelProvider.IsRetryable(Error(ModelErrorCodes.RateLimited, "429 rate_limit_exceeded")), "Gemini 429 rate limit");
        Check(RetryingModelProvider.IsRetryable(Error(ModelErrorCodes.RateLimited, "http_429")), "OpenAI-compatible 429");
        Check(RetryingModelProvider.IsRetryable(Error(ModelErrorCodes.ProviderError, "503")), "Gemini 503 without a code");
        Check(RetryingModelProvider.IsRetryable(Error(ModelErrorCodes.ProviderError, "503 UNAVAILABLE")), "Gemini 503 with a code");
        Check(RetryingModelProvider.IsRetryable(Error(ModelErrorCodes.ProviderError, "http_503")), "OpenAI-compatible 503");

        Check(!RetryingModelProvider.IsRetryable(null), "no error");
        Check(!RetryingModelProvider.IsRetryable(Error(ModelErrorCodes.QuotaExceeded, "429 quota_exceeded")), "quota is not retried");
        Check(!RetryingModelProvider.IsRetryable(Error(ModelErrorCodes.AuthFailed, "401")), "auth is not retried");
        Check(!RetryingModelProvider.IsRetryable(Error(ModelErrorCodes.Timeout, "timeout")), "timeout is not retried");
        Check(!RetryingModelProvider.IsRetryable(Error(ModelErrorCodes.Network, "network")), "network is not retried");
        Check(!RetryingModelProvider.IsRetryable(Error(ModelErrorCodes.ProviderError, "500")), "500 is not retried");
        Check(!RetryingModelProvider.IsRetryable(Error(ModelErrorCodes.ProviderError, "http_5030")), "only exactly 503");
        Check(!RetryingModelProvider.IsRetryable(Error(ModelErrorCodes.ProviderError, "5031 x")), "only exactly 503");
        Check(!RetryingModelProvider.IsRetryable(Error(ModelErrorCodes.ProviderError, null)), "no provider code");
    }

    static async Task RateLimitThenSuccess()
    {
        var inner = new FakeProvider(Fail(ModelErrorCodes.RateLimited, "429 rate_limit_exceeded"), Ok("やあ"));
        var waits = new List<TimeSpan>();
        var logs = new List<string>();
        using var provider = new RetryingModelProvider(inner, () => 30000, logs.Add,
            delay: (span, _) => { waits.Add(span); return Task.CompletedTask; });

        ModelGenerateResultPayload result = await provider.GenerateAsync(Request(30000));

        Check(result.Error is null && result.Text == "やあ", "the second try's reply is returned");
        Check(inner.TimeoutsSeen.Count == 2, $"two tries (got {inner.TimeoutsSeen.Count})");
        Check(waits.Count == 1 && waits[0] == TimeSpan.FromSeconds(1), "waits 1 s once");
        Check(logs.Any(l => l.Contains("retry 1/2") && l.Contains("rate_limited")), "the retry is logged with the code");
    }

    static async Task ServiceUnavailableGivesUpAfterTwoRetries()
    {
        var inner = new FakeProvider(Fail(ModelErrorCodes.ProviderError, "503 UNAVAILABLE"));
        var waits = new List<TimeSpan>();
        using var provider = new RetryingModelProvider(inner, () => 30000,
            delay: (span, _) => { waits.Add(span); return Task.CompletedTask; });

        ModelGenerateResultPayload result = await provider.GenerateAsync(Request(30000));

        Check(inner.TimeoutsSeen.Count == 3, $"1 try + 2 retries (got {inner.TimeoutsSeen.Count})");
        Check(waits.SequenceEqual(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2) }), "waits 1 s then 2 s");
        Check(result.Error is { Code: ModelErrorCodes.ProviderError, ProviderCode: "503 UNAVAILABLE" }, "the last error is returned as it was");

        // Not retryable: one try only.
        var quota = new FakeProvider(Fail(ModelErrorCodes.QuotaExceeded, "429 quota_exceeded"));
        using var quotaProvider = new RetryingModelProvider(quota, () => 30000, delay: (_, _) => Task.CompletedTask);
        ModelGenerateResultPayload quotaResult = await quotaProvider.GenerateAsync(Request(30000));
        Check(quota.TimeoutsSeen.Count == 1 && quotaResult.Error?.Code == ModelErrorCodes.QuotaExceeded, "quota is returned at once");
    }

    static async Task RetriesStayInsideTheTimeout()
    {
        // Short budget: 3.9 s timeout, the 1 s wait would leave < 3 s, so no retry.
        var inner = new FakeProvider(Fail(ModelErrorCodes.RateLimited, "http_429"), Ok("届いた"));
        var logs = new List<string>();
        using var shortProvider = new RetryingModelProvider(inner, () => 30000, logs.Add, delay: (_, _) => Task.CompletedTask);
        ModelGenerateResultPayload shortResult = await shortProvider.GenerateAsync(Request(3900));
        Check(inner.TimeoutsSeen.Count == 1 && shortResult.Error?.Code == ModelErrorCodes.RateLimited, "no retry with a 3.9 s budget");
        Check(logs.Any(l => l.Contains("not retried")), "the skipped retry is logged");

        // The default timeout is used when the request has none; later tries get only what is left.
        var inner2 = new FakeProvider(Fail(ModelErrorCodes.RateLimited, "http_429"), Ok("届いた"));
        using var provider = new RetryingModelProvider(inner2, () => 10000,
            delay: (span, ct) => Task.Delay(span, ct), delaysMs: new[] { 300, 300 });
        ModelGenerateResultPayload result = await provider.GenerateAsync(Request(null));
        Check(result.Text == "届いた", "retried within the default timeout");
        Check(inner2.TimeoutsSeen.Count == 2, "two tries");
        Check(inner2.TimeoutsSeen[0] is > 9000 and <= 10000, $"first try gets the whole default timeout (got {inner2.TimeoutsSeen[0]})");
        Check(inner2.TimeoutsSeen[1] is > 0 and <= 9700, $"second try gets only what is left after the wait (got {inner2.TimeoutsSeen[1]})");
    }

    static async Task CancelDuringWait()
    {
        var inner = new FakeProvider(Fail(ModelErrorCodes.ProviderError, "http_503"), Ok("来ないはず"));
        using var cts = new CancellationTokenSource();
        using var provider = new RetryingModelProvider(inner, () => 30000, delay: (span, ct) =>
        {
            cts.Cancel();
            return Task.Delay(span, ct);
        });

        ModelGenerateResultPayload result = await provider.GenerateAsync(Request(30000), cts.Token);
        Check(result.Error?.Code == ModelErrorCodes.Cancelled, $"cancelled (got {result.Error?.Code})");
        Check(inner.TimeoutsSeen.Count == 1, "no try after the cancel");

        provider.Dispose();
        Check(inner.Disposed, "disposing the wrapper disposes the real provider");
    }

    sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<int, HttpResponseMessage> respond;
        public int CallCount;
        public StubHttpHandler(Func<int, HttpResponseMessage> respond) => this.respond = respond;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(Interlocked.Increment(ref CallCount)));
    }

    static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, new UTF8Encoding(false), "application/json") };

    static async Task FactoryWrapsHttpProviders()
    {
        string directory = Path.Combine(Path.GetTempPath(), "serene-busy-retry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var secrets = new SecretsStore(directory);
            secrets.SaveAiApiKey("unit-test-placeholder-token-not-real-000");

            string okBody = new JObject
            {
                ["steps"] = new JArray
                {
                    new JObject
                    {
                        ["type"] = "model_output",
                        ["content"] = new JArray { new JObject { ["type"] = "text", ["text"] = "混雑が解けた" } }
                    }
                }
            }.ToString(Formatting.None);
            using var handler = new StubHttpHandler(call => call == 1
                ? Json(HttpStatusCode.ServiceUnavailable, "{\"error\":{\"code\":\"unavailable\",\"message\":\"busy\"}}")
                : Json(HttpStatusCode.OK, okBody));

            using IModelProvider gemini = ModelProviderFactory.CreateFromSettings(
                new AiConnectionSettings { Provider = AiProviderIds.Gemini, TimeoutSeconds = 30 }, secrets, messageHandler: handler);
            Check(gemini is RetryingModelProvider { Inner: GeminiModelProvider }, "Gemini chat provider is wrapped");
            ModelGenerateResultPayload result = await gemini.GenerateAsync(Request(30000));
            Check(handler.CallCount == 2, $"503 then 200: two HTTP calls (got {handler.CallCount})");
            Check(result.Error is null && result.Text != null && result.Text.Contains("混雑が解けた"), $"the reply after 503 is returned (error {result.Error?.ProviderCode})");

            using IModelProvider openAi = ModelProviderFactory.CreateFromSettings(
                new AiConnectionSettings { Provider = AiProviderIds.OpenAiCompatible, Endpoint = "https://example.invalid/v1/chat/completions", Model = "m", TimeoutSeconds = 30 },
                secrets, messageHandler: handler);
            Check(openAi is RetryingModelProvider { Inner: OpenAiCompatibleModelProvider }, "OpenAI-compatible chat provider is wrapped");

            using IModelProvider cli = ModelProviderFactory.CreateFromSettings(
                new AiConnectionSettings { Provider = AiProviderIds.ClaudeCli, TimeoutSeconds = 30 }, secrets);
            Check(cli is CliModelProvider, "CLI provider is not wrapped");

            using IModelProvider draft = ModelProviderFactory.CreateForDraft(
                new AiConnectionSettings { Provider = AiProviderIds.Gemini, TimeoutSeconds = 30 }, "unit-test-placeholder-token-not-real-000", messageHandler: handler);
            Check(draft is GeminiModelProvider, "the connection test is not wrapped");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    static void MemoryFolderPathAndStrings()
    {
        string personaDirectory = Path.Combine(Path.GetTempPath(), "personas", "mogana");
        Check(PersonaStore.MemoryDirectoryOf(personaDirectory) == Path.Combine(personaDirectory, "kb"), "memory folder is <persona>\\kb");

        SettingsStrings s = SettingsStrings.LoadDefault();
        Check(s.PersonaMemoryOpenButton == "記憶のフォルダーを開く", $"button text from Settings.ja.json (got {s.PersonaMemoryOpenButton})");
        Check(s.PersonaMemoryLabel == "記憶", "label text");
        Check(s.PersonaMemoryHint.Contains("忘れます"), "hint says deleting a note makes the persona forget it");
    }
}
