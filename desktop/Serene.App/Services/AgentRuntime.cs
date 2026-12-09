#nullable enable
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using Serene.Agent.Core;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Backoff and crash-rate circuit breaker for Agent Runtime (message-contract 8):
// restarts after 1 -> 2 -> 4 -> 8 -> 16 s; stops after 5 crashes within 2 minutes.
internal sealed class AgentRestartPolicy
{
    public const int DefaultMaxCrashesInWindow = 5;
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(2);
    public static readonly int[] DefaultBackoffMs = { 1000, 2000, 4000, 8000, 16000 };

    private readonly int maxCrashesInWindow;
    private readonly long windowMs;
    private readonly int[] backoffMs;
    private readonly Func<long> clock;
    private readonly Queue<long> crashes = new();
    private readonly object gate = new();

    public AgentRestartPolicy(int maxCrashesInWindow = DefaultMaxCrashesInWindow, TimeSpan? window = null,
        int[]? backoffMs = null, Func<long>? clock = null)
    {
        if (maxCrashesInWindow < 1) throw new ArgumentOutOfRangeException(nameof(maxCrashesInWindow));
        this.maxCrashesInWindow = maxCrashesInWindow;
        this.windowMs = (long)(window ?? DefaultWindow).TotalMilliseconds;
        this.backoffMs = backoffMs is { Length: > 0 } ? backoffMs : DefaultBackoffMs;
        this.clock = clock ?? UnixTime.NowMilliseconds;
    }

    public int RecentCrashCount
    {
        get
        {
            lock (gate)
            {
                Prune(clock());
                return crashes.Count;
            }
        }
    }

    // Records a crash and returns true with the restart delay, or false when the crash limit is reached.
    public bool TryRecordCrash(out TimeSpan delay)
    {
        lock (gate)
        {
            long now = clock();
            Prune(now);
            crashes.Enqueue(now);
            if (crashes.Count >= maxCrashesInWindow)
            {
                delay = TimeSpan.Zero;
                return false;
            }
            int index = Math.Min(crashes.Count - 1, backoffMs.Length - 1);
            delay = TimeSpan.FromMilliseconds(backoffMs[index]);
            return true;
        }
    }

    public void Reset()
    {
        lock (gate) crashes.Clear();
    }

    private void Prune(long now)
    {
        while (crashes.Count > 0 && now - crashes.Peek() > windowMs)
            crashes.Dequeue();
    }
}

// Supervises Agent Core in either out-of-process Pipe A mode (default) or in-process InMemoryChannel mode (SERENE_AGENT_INPROCESS=1).
// Implements restart backoff, 5-crashes-in-2-minutes stop, manual restart and clean child process shutdown (message-contract 8, 9).
[SupportedOSPlatform("windows")]
internal sealed class AgentRuntime : IAsyncDisposable
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private readonly AgentCoordinator coordinator;
    private readonly bool inProcess;
    private readonly string agentExecutablePath;
    private readonly AgentRestartPolicy restartPolicy;
    private readonly Func<IDialogueResponder> responderFactory;
    private readonly Func<int?>? agentTimeoutMsProvider;
    private readonly Action<string> log;
    private readonly object lifecycleGate = new();
    private CancellationTokenSource? runCts;
    private Task? supervisorTask;
    private Process? activeProcess;
    private IMessageChannel? activeChannel;
    private AgentSessionStatus status = AgentSessionStatus.Stopped;
    private bool versionMismatched;
    private int disposed;

    public AgentRuntime(
        AgentCoordinator coordinator,
        bool inProcess,
        string? agentExecutablePath = null,
        AgentRestartPolicy? restartPolicy = null,
        Func<IDialogueResponder>? responderFactory = null,
        Action<string>? log = null,
        Func<int?>? agentTimeoutMsProvider = null)
    {
        this.coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        this.inProcess = inProcess;
        this.agentExecutablePath = AgentExecutableResolver.ResolveOrDefault(agentExecutablePath);
        this.restartPolicy = restartPolicy ?? new AgentRestartPolicy();
        this.log = log ?? (_ => { });
        this.agentTimeoutMsProvider = agentTimeoutMsProvider;
        this.responderFactory = responderFactory ?? (() => DialogueResponderFactory.CreateFromEnvironment(log: m => this.log("Agent(inproc) " + m)));

        coordinator.ReadyChanged += ready =>
        {
            if (ready) SetStatus(AgentSessionStatus.Ready);
        };
        coordinator.VersionMismatchDetected += _ =>
        {
            versionMismatched = true;
            SetStatus(AgentSessionStatus.VersionMismatch);
        };
    }

    public event Action<AgentSessionStatus>? StatusChanged;

    public bool IsInProcess => inProcess;
    public AgentSessionStatus Status => status;
    public bool IsReady => coordinator.IsReady;

    public int? ActiveProcessId
    {
        get
        {
            lock (lifecycleGate)
            {
                try { return activeProcess is { HasExited: false } p ? p.Id : null; }
                catch (InvalidOperationException) { return null; }
            }
        }
    }

    public static string ResolveDefaultAgentExecutable(string? baseDirectory = null) =>
        AgentExecutableResolver.ResolveOrDefault(configuredPath: null, baseDirectory: baseDirectory);

    public void Start() => StartCore(AgentSessionStatus.Starting);

    // Manual restart after the 5-crashes-in-2-minutes stop or from the Settings window (message-contract 8).
    public void Restart()
    {
        restartPolicy.Reset();
        SetStatus(AgentSessionStatus.Reconnecting);
        StopCurrentRun(TimeSpan.FromSeconds(2));
        StartCore(AgentSessionStatus.Reconnecting);
    }

    private void StartCore(AgentSessionStatus initialStatus)
    {
        lock (lifecycleGate)
        {
            if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(AgentRuntime));
            if (supervisorTask is not null && !supervisorTask.IsCompleted) return;
            versionMismatched = false;
            runCts?.Dispose();
            runCts = new CancellationTokenSource();
            SetStatus(initialStatus);
            CancellationToken token = runCts.Token;
            supervisorTask = Task.Run(() => SuperviseAsync(token), token);
        }
    }

    public Task<DialogueReplyPayload> SendUserMessageAsync(string text, string? conversationId = null,
        CancellationToken cancellationToken = default, TimeSpan? timeout = null) =>
        coordinator.SendUserMessageAsync(text, conversationId, cancellationToken, timeout);

    public Task<(DialogueReplyPayload Reply, string PersonaId)> SendUserMessageWithPersonaAsync(string text, string? conversationId = null,
        CancellationToken cancellationToken = default, TimeSpan? timeout = null) =>
        coordinator.SendUserMessageWithPersonaAsync(text, conversationId, cancellationToken, timeout);

    private async Task SuperviseAsync(CancellationToken stop)
    {
        log($"AgentRuntime started (mode={(inProcess ? "in-process" : "pipe")}).");
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (inProcess)
                    await RunInProcessOnceAsync(stop).ConfigureAwait(false);
                else
                    await RunProcessOnceAsync(stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log($"Agent session error: {ex.Message}");
            }

            if (stop.IsCancellationRequested) break;
            if (versionMismatched)
            {
                coordinator.FailPendingDialogues("AI の版が合いません。");
                break;
            }

            if (!restartPolicy.TryRecordCrash(out TimeSpan delay))
            {
                log("Agent crashed too many times within the window; automatic restart stopped.");
                SetStatus(AgentSessionStatus.Failed);
                coordinator.FailPendingDialogues("AI を起動できません。");
                break;
            }

            SetStatus(AgentSessionStatus.Reconnecting);
            log($"Agent stopped unexpectedly; restarting in {delay.TotalSeconds:0.#} s.");
            try { await Task.Delay(delay, stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task RunInProcessOnceAsync(CancellationToken stop)
    {
        // In-process mode (SERENE_AGENT_INPROCESS) runs inside the host process, so ai.timeoutSeconds is not passed via child process environment variables.
        var (systemChannel, agentChannel) = InMemoryChannel.CreatePair(
            MessageSource.System,
            MessageSource.Agent,
            sideALog: m => log("PipeA(mem/sys) " + m),
            sideBLog: m => log("PipeA(mem/agent) " + m));

        SetActiveChannel(systemChannel);
        var host = new AgentCoreHost(responderFactory(), log: m => log("Agent(inproc) " + m));
        Task agentTask = Task.Run(async () =>
        {
            try { await host.RunAsync(agentChannel, stop).ConfigureAwait(false); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) { log("Agent(inproc) exited with error: " + ex.Message); }
            finally { await agentChannel.DisposeAsync().ConfigureAwait(false); }
        }, CancellationToken.None);

        try
        {
            await coordinator.ServeChannelAsync(systemChannel, stop).ConfigureAwait(false);
        }
        finally
        {
            ClearActiveChannel(systemChannel);
            await systemChannel.DisposeAsync().ConfigureAwait(false);
            await agentChannel.DisposeAsync().ConfigureAwait(false);
            try { await agentTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch { }
        }
    }

    private async Task RunProcessOnceAsync(CancellationToken stop)
    {
        if (!File.Exists(agentExecutablePath))
            throw new FileNotFoundException($"Agent executable not found: {Path.GetFileName(agentExecutablePath)}");

        await using var pipeServer = new AgentPipeServer();
        Process process = StartAgentProcess(pipeServer.PipeName);
        SetActiveProcess(process);
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(stop);
            connectCts.CancelAfter(ConnectTimeout);

            Task<NamedPipeChannel> acceptTask = pipeServer.AcceptAsync(m => log("PipeA " + m), connectCts.Token);
            Task exitTask = process.WaitForExitAsync(stop);
            Task first = await Task.WhenAny(acceptTask, exitTask).ConfigureAwait(false);
            if (first != acceptTask)
            {
                connectCts.Cancel();
                log($"Agent process exited before connecting (exitCode={SafeExitCode(process)}).");
                return;
            }

            NamedPipeChannel channel = await acceptTask.ConfigureAwait(false);
            SetActiveChannel(channel);
            try
            {
                await coordinator.ServeChannelAsync(channel, stop).ConfigureAwait(false);
            }
            finally
            {
                ClearActiveChannel(channel);
                await channel.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            TerminateProcessIfAlive(process, TimeSpan.FromSeconds(2));
            ClearActiveProcess(process);
            process.Dispose();
        }
    }

    internal static int? ResolveChildTimeoutMs(AiConnectionSettings? aiSettings) =>
        aiSettings is null
            ? null
            : AiConnectionSettings.ClampTimeoutSeconds(aiSettings.TimeoutSeconds) * 1000;

    internal static ProcessStartInfo BuildAgentProcessStartInfo(
        string executablePath,
        string pipeName,
        int? modelTimeoutMs = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executablePath))!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("--pipe");
        startInfo.ArgumentList.Add(pipeName);

        if (modelTimeoutMs is > 0)
        {
            startInfo.Environment[LlmDialogueResponder.TimeoutEnvironmentVariable] =
                modelTimeoutMs.Value.ToString(CultureInfo.InvariantCulture);
        }

        return startInfo;
    }

    private Process StartAgentProcess(string pipeName)
    {
        ProcessStartInfo startInfo = BuildAgentProcessStartInfo(
            agentExecutablePath,
            pipeName,
            agentTimeoutMsProvider?.Invoke());

        Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start Serene.Agent process.");

        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                log("AgentStdErr " + e.Data);
        };
        process.BeginErrorReadLine();
        log($"Started Agent process pid={process.Id} pipe={pipeName}.");
        return process;
    }

    private void TerminateProcessIfAlive(Process process, TimeSpan gracefulWait)
    {
        try
        {
            if (process.HasExited) return;
            if (process.WaitForExit((int)gracefulWait.TotalMilliseconds)) return;
            log($"Agent process pid={process.Id} did not exit in time; terminating.");
            process.Kill(entireProcessTree: true);
            process.WaitForExit(1000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already exited.
        }
    }

    private static int? SafeExitCode(Process process)
    {
        try { return process.HasExited ? process.ExitCode : null; }
        catch (InvalidOperationException) { return null; }
    }

    private void SetActiveProcess(Process process)
    {
        lock (lifecycleGate) activeProcess = process;
    }

    private void ClearActiveProcess(Process process)
    {
        lock (lifecycleGate)
        {
            if (ReferenceEquals(activeProcess, process)) activeProcess = null;
        }
    }

    private void SetActiveChannel(IMessageChannel channel)
    {
        lock (lifecycleGate) activeChannel = channel;
    }

    private void ClearActiveChannel(IMessageChannel channel)
    {
        lock (lifecycleGate)
        {
            if (ReferenceEquals(activeChannel, channel)) activeChannel = null;
        }
    }

    private void SetStatus(AgentSessionStatus next)
    {
        if (status == next) return;
        status = next;
        StatusChanged?.Invoke(next);
    }

    // Synchronous shutdown safe to call from WPF Window.OnClosed without deadlocking the Dispatcher.
    public void Shutdown(TimeSpan waitTimeout)
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        StopCurrentRun(waitTimeout);
        coordinator.Dispose();
        SetStatus(AgentSessionStatus.Stopped);
    }

    private void StopCurrentRun(TimeSpan waitTimeout)
    {
        CancellationTokenSource? cts;
        Task? task;
        IMessageChannel? channel;
        Process? proc;
        lock (lifecycleGate)
        {
            cts = runCts;
            runCts = null;
            task = supervisorTask;
            supervisorTask = null;
            channel = activeChannel;
            proc = activeProcess;
        }

        try { cts?.Cancel(); } catch { }
        try { channel?.DisposeAsync().AsTask().Wait(TimeSpan.FromMilliseconds(500)); } catch { }

        if (task is not null)
        {
            try { task.Wait(waitTimeout); }
            catch (AggregateException) { }
        }

        if (proc is not null)
            TerminateProcessIfAlive(proc, TimeSpan.FromSeconds(1));

        cts?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        CancellationTokenSource? cts;
        Task? task;
        IMessageChannel? channel;
        Process? proc;
        lock (lifecycleGate)
        {
            cts = runCts;
            runCts = null;
            task = supervisorTask;
            supervisorTask = null;
            channel = activeChannel;
            proc = activeProcess;
        }

        try { cts?.Cancel(); } catch { }
        if (channel is not null)
        {
            try { await channel.DisposeAsync().ConfigureAwait(false); } catch { }
        }
        if (task is not null)
        {
            try { await task.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
            catch { }
        }
        if (proc is not null)
            TerminateProcessIfAlive(proc, TimeSpan.FromSeconds(1));

        cts?.Dispose();
        coordinator.Dispose();
        SetStatus(AgentSessionStatus.Stopped);
    }
}
