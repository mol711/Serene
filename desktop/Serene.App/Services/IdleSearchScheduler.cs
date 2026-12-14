#nullable enable
using Serene.Agent.Core;

namespace Serene.Desktop;

// Runs autonomous background web searches while the user is away (K2 Part 2, message-contract §5.11):
// - Controlled by TaskSettings.IdleSearchEnabled (default OFF).
// - Starts only after IdleThreshold (default 30 minutes) without chat input.
// - Enforces MaxDailySearches (default 3) per local calendar day.
// - Never starts while a task is running, a reply is pending, or the session is unavailable.
// - Picks search queries strictly from persona.json searchTopics (never user messages or KB user_fact).
internal sealed class IdleSearchScheduler : IDisposable
{
    public static readonly TimeSpan DefaultIdleThreshold = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMinutes(1);
    public const int DefaultMaxDailySearches = 3;

    private readonly Func<TaskSettings> taskSettingsProvider;
    private readonly Func<bool> canStartProvider;
    private readonly Func<IReadOnlyList<string>> topicsProvider;
    private readonly Func<string, CancellationToken, Task<bool>> executeSearchAsync;
    private readonly Func<DateTimeOffset> clock;
    private readonly Func<TimeSpan>? idleDurationProvider;
    private readonly TimeSpan idleThreshold;
    private readonly TimeSpan minIntervalBetweenSearches;
    private readonly TimeSpan pollInterval;
    private readonly int maxDailySearches;
    private readonly Action<string> log;

    private readonly object stateGate = new();
    private DateTimeOffset lastUserInputAt;
    private DateTimeOffset? lastSearchAt;
    private DateOnly lastCountDate;
    private int dailyCount;
    private int nextTopicIndex;
    private int runningFlag;
    private int disposed;
    private CancellationTokenSource? loopCts;
    private Task? loopTask;

    public IdleSearchScheduler(
        Func<TaskSettings> taskSettingsProvider,
        Func<bool> canStartProvider,
        Func<IReadOnlyList<string>> topicsProvider,
        Func<string, CancellationToken, Task<bool>> executeSearchAsync,
        Func<DateTimeOffset>? clock = null,
        Func<TimeSpan>? idleDurationProvider = null,
        TimeSpan? idleThreshold = null,
        TimeSpan? minIntervalBetweenSearches = null,
        TimeSpan? pollInterval = null,
        int maxDailySearches = DefaultMaxDailySearches,
        Action<string>? log = null)
    {
        this.taskSettingsProvider = taskSettingsProvider ?? throw new ArgumentNullException(nameof(taskSettingsProvider));
        this.canStartProvider = canStartProvider ?? throw new ArgumentNullException(nameof(canStartProvider));
        this.topicsProvider = topicsProvider ?? throw new ArgumentNullException(nameof(topicsProvider));
        this.executeSearchAsync = executeSearchAsync ?? throw new ArgumentNullException(nameof(executeSearchAsync));
        this.clock = clock ?? (() => DateTimeOffset.Now);
        this.idleDurationProvider = idleDurationProvider;
        this.idleThreshold = idleThreshold is { Ticks: >= 0 } t ? t : DefaultIdleThreshold;
        this.minIntervalBetweenSearches = minIntervalBetweenSearches is { Ticks: >= 0 } m ? m : TimeSpan.Zero;
        this.pollInterval = pollInterval is { Ticks: > 0 } p ? p : DefaultPollInterval;
        this.maxDailySearches = maxDailySearches > 0 ? maxDailySearches : DefaultMaxDailySearches;
        this.log = log ?? (_ => { });

        DateTimeOffset initial = this.clock();
        lastUserInputAt = initial;
        lastCountDate = new DateOnly(initial.Year, initial.Month, initial.Day);
    }

    public int DailyCount
    {
        get
        {
            DateTimeOffset now = clock();
            var today = new DateOnly(now.Year, now.Month, now.Day);
            lock (stateGate)
            {
                return lastCountDate == today ? dailyCount : 0;
            }
        }
    }

    public void RecordUserInput()
    {
        DateTimeOffset now = clock();
        lock (stateGate)
        {
            lastUserInputAt = now;
        }
    }

    public void Start()
    {
        lock (stateGate)
        {
            if (Volatile.Read(ref disposed) != 0 || loopTask is not null)
                return;

            loopCts = new CancellationTokenSource();
            CancellationToken token = loopCts.Token;
            loopTask = Task.Run(() => PollLoopAsync(token), token);
        }
    }

    public async Task<bool> TryRunOnceAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref disposed) != 0 || cancellationToken.IsCancellationRequested)
            return false;

        TaskSettings currentSettings = taskSettingsProvider();
        if (!currentSettings.IdleSearchEnabled)
            return false;

        if (!canStartProvider())
            return false;

        if (Interlocked.CompareExchange(ref runningFlag, 1, 0) != 0)
            return false;

        try
        {
            DateTimeOffset now = clock();
            var today = new DateOnly(now.Year, now.Month, now.Day);
            TimeSpan idleDuration = idleDurationProvider is not null
                ? idleDurationProvider()
                : now - ReadLastUserInputAt();

            if (idleDuration < idleThreshold)
                return false;

            IReadOnlyList<string> rawTopics = topicsProvider() ?? Array.Empty<string>();
            IReadOnlyList<string> validTopics = SanitizeTopics(rawTopics);
            if (validTopics.Count == 0)
                return false;

            string selectedTopic;
            lock (stateGate)
            {
                if (lastCountDate != today)
                {
                    lastCountDate = today;
                    dailyCount = 0;
                }

                if (dailyCount >= maxDailySearches)
                    return false;

                if (minIntervalBetweenSearches > TimeSpan.Zero &&
                    lastSearchAt.HasValue &&
                    (now - lastSearchAt.Value) < minIntervalBetweenSearches)
                {
                    return false;
                }

                selectedTopic = validTopics[nextTopicIndex % validTopics.Count];
            }

            // Re-verify right before launching search in case a dialogue or task started concurrently.
            if (!taskSettingsProvider().IdleSearchEnabled || !canStartProvider())
                return false;

            bool started = await executeSearchAsync(selectedTopic, cancellationToken).ConfigureAwait(false);
            if (!started)
                return false;

            DateTimeOffset finishedNow = clock();
            lock (stateGate)
            {
                var finishedToday = new DateOnly(finishedNow.Year, finishedNow.Month, finishedNow.Day);
                if (lastCountDate != finishedToday)
                {
                    lastCountDate = finishedToday;
                    dailyCount = 0;
                }
                dailyCount++;
                nextTopicIndex++;
                lastSearchAt = finishedNow;
            }
            log($"Idle search completed for topic index (daily={DailyCount}/{maxDailySearches}).");
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            log($"Idle search failed ({ex.GetType().Name}): {ex.Message}");
            return false;
        }
        finally
        {
            Volatile.Write(ref runningFlag, 0);
        }
    }

    private DateTimeOffset ReadLastUserInputAt()
    {
        lock (stateGate) return lastUserInputAt;
    }

    private async Task PollLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(pollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                await TryRunOnceAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown.
        }
    }

    private static IReadOnlyList<string> SanitizeTopics(IReadOnlyList<string> rawTopics)
    {
        if (rawTopics.Count == 0)
            return Array.Empty<string>();

        var doc = new PersonaDocument { SearchTopics = rawTopics.ToList() };
        return PersonaDocument.GetValidSearchTopics(doc);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        CancellationTokenSource? cts;
        lock (stateGate)
        {
            cts = loopCts;
            loopCts = null;
        }
        try { cts?.Cancel(); } catch { }
        cts?.Dispose();
    }
}
