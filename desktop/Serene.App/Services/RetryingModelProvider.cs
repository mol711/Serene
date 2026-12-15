#nullable enable
using System.Diagnostics;
using System.Text.RegularExpressions;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Retries a reply that failed because the AI service was busy (2026-12-15, serene-stability 3.1 item 2):
// - only HTTP 429 that is a rate limit (rate_limited; not quota_exceeded) and HTTP 503 (Gemini "503 ...",
//   OpenAI-compatible "http_503");
// - at most 2 more tries, waiting 1 s and then 2 s first;
// - all tries share the request's own timeoutMs, so the Agent never waits longer than before. A try is skipped when
//   less than MinAttemptMs would be left after the wait; the last error is returned as it was.
// Cancellation (model.cancel, disconnect) stops the wait at once and returns cancelled.
internal sealed class RetryingModelProvider : IModelProvider
{
    public const int MaxRetries = 2;
    public const int MinAttemptMs = 3000;
    private static readonly int[] DefaultDelaysMs = { 1000, 2000 };
    private static readonly Regex ServiceUnavailableCode = new(@"^(http_)?503(\s|$)", RegexOptions.CultureInvariant);

    private readonly IModelProvider inner;
    private readonly Func<int> defaultTimeoutMsProvider;
    private readonly IReadOnlyList<int> delaysMs;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly Action<string> log;

    public RetryingModelProvider(
        IModelProvider inner,
        Func<int> defaultTimeoutMsProvider,
        Action<string>? log = null,
        IReadOnlyList<int>? delaysMs = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
        this.defaultTimeoutMsProvider = defaultTimeoutMsProvider ?? throw new ArgumentNullException(nameof(defaultTimeoutMsProvider));
        this.delaysMs = delaysMs ?? DefaultDelaysMs;
        this.delay = delay ?? Task.Delay;
        this.log = log ?? (_ => { });
    }

    internal IModelProvider Inner => inner;

    public static bool IsRetryable(ModelError? error)
    {
        if (error is null) return false;
        if (string.Equals(error.Code, ModelErrorCodes.RateLimited, StringComparison.Ordinal)) return true;
        return string.Equals(error.Code, ModelErrorCodes.ProviderError, StringComparison.Ordinal)
            && error.ProviderCode is { } providerCode
            && ServiceUnavailableCode.IsMatch(providerCode.Trim());
    }

    public async Task<ModelGenerateResultPayload> GenerateAsync(
        ModelGeneratePayload request,
        CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));

        int budgetMs = request.TimeoutMs is > 0 ? request.TimeoutMs.Value : Math.Max(1, defaultTimeoutMsProvider());
        var clock = Stopwatch.StartNew();
        int attempt = 0;
        while (true)
        {
            int remainingMs = budgetMs - (int)clock.ElapsedMilliseconds;
            var attemptRequest = new ModelGeneratePayload { Messages = request.Messages, TimeoutMs = Math.Max(1, remainingMs) };
            ModelGenerateResultPayload result = await inner.GenerateAsync(attemptRequest, cancellationToken).ConfigureAwait(false);

            if (!IsRetryable(result.Error) || attempt >= MaxRetries || attempt >= delaysMs.Count) return result;

            int waitMs = delaysMs[attempt];
            int leftAfterWait = budgetMs - (int)clock.ElapsedMilliseconds - waitMs;
            if (leftAfterWait < MinAttemptMs)
            {
                log($"model.generate not retried: code={result.Error!.Code} providerCode={result.Error.ProviderCode ?? "-"} (only {Math.Max(0, leftAfterWait)} ms would be left).");
                return result;
            }

            attempt++;
            log($"model.generate retry {attempt}/{MaxRetries} in {waitMs} ms: code={result.Error!.Code} providerCode={result.Error.ProviderCode ?? "-"}");
            try
            {
                await delay(TimeSpan.FromMilliseconds(waitMs), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new ModelGenerateResultPayload
                {
                    Error = new ModelError { Code = ModelErrorCodes.Cancelled, ProviderCode = "cancelled", Message = "Generation was cancelled." }
                };
            }
        }
    }

    public void Dispose() => inner.Dispose();
}
