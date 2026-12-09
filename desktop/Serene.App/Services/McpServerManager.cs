#nullable enable
using System.IO;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json.Linq;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Abstraction used by AgentCoordinator so Pipe A tool.call / tools.changed stays decoupled from stdio lifecycle.
internal interface IMcpToolHost
{
    event Action? AvailableToolsChanged;
    IReadOnlyList<ToolDescriptor> GetAvailableToolDescriptors();
    Task<ToolResultPayload> CallToolAsync(
        ToolCallPayload request,
        string personaDisplayName,
        CancellationToken cancellationToken = default);
    void CancelPendingApprovalsForConversation(string conversationId);
}

internal sealed record McpStatusSummary(int TotalCount, int RunningCount);

internal sealed record McpServerStatusSnapshot(
    string Id,
    string Name,
    string Command,
    IReadOnlyList<string> Args,
    IReadOnlyList<string> EnvNames,
    bool Enabled,
    McpServerRunState RunState,
    int ToolCount,
    string? LastError);

internal sealed record McpRunningToolSnapshot(
    string ServerId,
    string ServerName,
    string ToolName,
    string QualifiedName,
    string Description,
    bool? ReadOnlyHint,
    bool? DestructiveHint,
    McpToolPolicy EffectivePolicy);

internal sealed record McpServerSaveRequest(
    string? ExistingServerId,
    string Name,
    string Command,
    IReadOnlyList<string> Args,
    IReadOnlyList<string> EnvNames,
    IReadOnlyDictionary<string, string?> SecretEnvUpdates,
    bool Enabled);

internal sealed record McpServerSaveResult(
    bool Succeeded,
    string? ServerId,
    McpValidationErrorKind ValidationError,
    string? ErrorMessage);

// Manages configured stdio MCP servers via ModelContextProtocol.Core 2.4.1 (U4 §1, §2).
// - Starts enabled servers at app startup (15s timeout); stops all cleanly on shutdown leaving no child processes.
// - Never passes ILoggerFactory to the SDK so Trace logs never emit command arguments.
// - Re-validates command and args immediately before process launch.
// - Never auto-restarts crashed servers (user restarts via C-1).
// - Enforces per-tool policy (ask / allow-for-session / deny), 60s approval timeout, 30s tool call timeout, and 4,000-char truncation.
internal sealed class McpServerManager : IMcpToolHost, IAsyncDisposable
{
    public static readonly TimeSpan DefaultStartupTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan DefaultToolCallTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultShutdownTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DiscoverProbeTimeout = TimeSpan.FromSeconds(2);

    private sealed record DiscoveredTool(
        string ServerId,
        string ServerName,
        string OriginalName,
        string QualifiedName,
        string Description,
        JObject? InputSchema,
        bool? ReadOnlyHint,
        bool? DestructiveHint);

    private sealed class ManagedServer
    {
        public ManagedServer(McpServerConfig config)
        {
            Config = config;
        }

        public McpServerConfig Config { get; set; }
        public McpServerRunState RunState { get; set; } = McpServerRunState.Stopped;
        public string? LastError { get; set; }
        public McpClient? Client { get; set; }
        public List<DiscoveredTool> Tools { get; set; } = new();
        public int Generation { get; set; }
        public bool StoppingIntentionally { get; set; }
        public SemaphoreSlim LifecycleGate { get; } = new(1, 1);
    }

    private readonly SettingsStore settingsStore;
    private readonly SecretsStore secretsStore;
    private readonly McpToolPolicyManager policyManager;
    private readonly McpToolApprovalGate approvalGate;
    private readonly TimeSpan startupTimeout;
    private readonly TimeSpan toolCallTimeout;
    private readonly TimeSpan shutdownTimeout;
    private readonly Action<string> log;
    private readonly object stateGate = new();
    private readonly List<ManagedServer> servers = new();
    private int disposed;

    public McpServerManager(
        SettingsStore settingsStore,
        SecretsStore secretsStore,
        McpToolApprovalGate? approvalGate = null,
        McpToolPolicyManager? policyManager = null,
        Action<string>? log = null,
        TimeSpan? startupTimeout = null,
        TimeSpan? toolCallTimeout = null,
        TimeSpan? shutdownTimeout = null)
    {
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        this.secretsStore = secretsStore ?? throw new ArgumentNullException(nameof(secretsStore));
        this.approvalGate = approvalGate ?? new McpToolApprovalGate();
        this.log = log ?? (_ => { });
        this.startupTimeout = startupTimeout is { Ticks: > 0 } st ? st : DefaultStartupTimeout;
        this.toolCallTimeout = toolCallTimeout is { Ticks: > 0 } ct ? ct : DefaultToolCallTimeout;
        this.shutdownTimeout = shutdownTimeout is { Ticks: > 0 } sh ? sh : DefaultShutdownTimeout;

        McpSettings loaded = settingsStore.LoadMcpSettings(this.log);
        this.policyManager = policyManager ?? new McpToolPolicyManager(loaded.ToolPolicies);
        if (policyManager is not null && loaded.ToolPolicies.Count > 0)
            this.policyManager.LoadSavedPolicies(loaded.ToolPolicies);

        foreach (McpServerConfig cfg in loaded.Servers)
        {
            servers.Add(new ManagedServer(cfg));
        }
    }

    public McpToolApprovalGate ApprovalGate => approvalGate;
    public McpToolPolicyManager PolicyManager => policyManager;

    public event Action? StateChanged;
    public event Action? AvailableToolsChanged;

    public McpStatusSummary GetStatusSummary()
    {
        lock (stateGate)
        {
            int total = servers.Count;
            int running = servers.Count(s => s.RunState == McpServerRunState.Running);
            return new McpStatusSummary(total, running);
        }
    }

    public IReadOnlyList<McpServerStatusSnapshot> GetServerSnapshots()
    {
        lock (stateGate)
        {
            return servers.Select(s => new McpServerStatusSnapshot(
                Id: s.Config.Id,
                Name: s.Config.Name,
                Command: s.Config.Command,
                Args: s.Config.Args.ToList(),
                EnvNames: s.Config.EnvNames.ToList(),
                Enabled: s.Config.Enabled,
                RunState: s.RunState,
                ToolCount: s.Tools.Count,
                LastError: s.LastError)).ToList();
        }
    }

    public IReadOnlyList<McpRunningToolSnapshot> GetRunningToolSnapshots()
    {
        List<DiscoveredTool> allTools;
        lock (stateGate)
        {
            allTools = servers
                .Where(s => s.RunState == McpServerRunState.Running)
                .SelectMany(s => s.Tools)
                .ToList();
        }

        return allTools.Select(t => new McpRunningToolSnapshot(
            ServerId: t.ServerId,
            ServerName: t.ServerName,
            ToolName: t.OriginalName,
            QualifiedName: t.QualifiedName,
            Description: t.Description,
            ReadOnlyHint: t.ReadOnlyHint,
            DestructiveHint: t.DestructiveHint,
            EffectivePolicy: policyManager.ResolvePolicy(t.QualifiedName, t.ReadOnlyHint))).ToList();
    }

    // Returns only tools from running servers whose effective policy is not Deny (message-contract §5.7).
    public IReadOnlyList<ToolDescriptor> GetAvailableToolDescriptors()
    {
        List<DiscoveredTool> allTools;
        lock (stateGate)
        {
            allTools = servers
                .Where(s => s.RunState == McpServerRunState.Running)
                .SelectMany(s => s.Tools)
                .ToList();
        }

        var descriptors = new List<ToolDescriptor>();
        foreach (DiscoveredTool tool in allTools)
        {
            if (policyManager.ResolvePolicy(tool.QualifiedName, tool.ReadOnlyHint) == McpToolPolicy.Deny)
                continue;

            descriptors.Add(new ToolDescriptor
            {
                Name = tool.QualifiedName,
                Description = tool.Description,
                InputSchema = tool.InputSchema is not null ? (JObject)tool.InputSchema.DeepClone() : null
            });
        }

        return descriptors;
    }

    public async Task StartEnabledServersAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref disposed) != 0) return;

        List<string> ids;
        lock (stateGate)
        {
            ids = servers.Where(s => s.Config.Enabled).Select(s => s.Config.Id).ToList();
        }

        if (ids.Count == 0) return;

        Task[] tasks = ids.Select(id => StartServerAsync(id, cancellationToken)).ToArray();
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public async Task<bool> StartServerAsync(string serverId, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref disposed) != 0) return false;
        ManagedServer? server = FindServer(serverId);
        if (server is null) return false;

        await server.LifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref disposed) != 0) return false;
            return await StartServerLockedAsync(server, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            server.LifecycleGate.Release();
        }
    }

    public async Task<bool> RestartServerAsync(string serverId, CancellationToken cancellationToken = default) =>
        await StartServerAsync(serverId, cancellationToken).ConfigureAwait(false);

    public async Task StopServerAsync(string serverId)
    {
        ManagedServer? server = FindServer(serverId);
        if (server is null) return;

        await server.LifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await StopServerLockedAsync(server, McpServerRunState.Stopped, lastError: null).ConfigureAwait(false);
        }
        finally
        {
            server.LifecycleGate.Release();
        }
    }

    public async Task StopAllAsync()
    {
        approvalGate.CancelAll();

        List<ManagedServer> snapshot;
        lock (stateGate) snapshot = servers.ToList();

        Task[] tasks = snapshot.Select(async server =>
        {
            await server.LifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await StopServerLockedAsync(server, McpServerRunState.Stopped, lastError: null).ConfigureAwait(false);
            }
            finally
            {
                server.LifecycleGate.Release();
            }
        }).ToArray();

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    // Synchronous shutdown safe to call from WPF Window.OnClosed without deadlocking the Dispatcher.
    public void Shutdown(TimeSpan waitTimeout)
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        approvalGate.CancelAll();
        try
        {
            Task.Run(StopAllCoreOnDisposeAsync).Wait(waitTimeout);
        }
        catch (AggregateException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        approvalGate.CancelAll();
        await StopAllCoreOnDisposeAsync().ConfigureAwait(false);
    }

    public async Task<McpServerSaveResult> SaveServerAsync(
        McpServerSaveRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));

        List<McpServerConfig> existingConfigs;
        ManagedServer? existingServer = null;
        string? previousName = null;
        lock (stateGate)
        {
            existingConfigs = servers.Select(s => s.Config.Clone()).ToList();
            if (!string.IsNullOrWhiteSpace(request.ExistingServerId))
            {
                existingServer = servers.FirstOrDefault(s =>
                    string.Equals(s.Config.Id, request.ExistingServerId, StringComparison.Ordinal));
                previousName = existingServer?.Config.Name;
            }
        }

        string serverId = existingServer is not null
            ? existingServer.Config.Id
            : McpCommandValidator.GenerateServerId();

        var candidate = new McpServerConfig
        {
            Id = serverId,
            Name = (request.Name ?? string.Empty).Trim(),
            Command = (request.Command ?? string.Empty).Trim(),
            Args = request.Args?.ToList() ?? new List<string>(),
            EnvNames = request.EnvNames?.Select(n => (n ?? string.Empty).Trim()).Where(n => !string.IsNullOrEmpty(n)).ToList() ?? new List<string>(),
            Enabled = request.Enabled
        };

        McpValidationResult validation = McpCommandValidator.ValidateServerConfig(candidate, existingConfigs);
        if (!validation.IsValid)
        {
            return new McpServerSaveResult(false, null, validation.ErrorKind, null);
        }

        try
        {
            secretsStore.SaveMcpEnvValues(
                serverId,
                request.SecretEnvUpdates,
                keepEnvNames: candidate.EnvNames,
                log: m => log("Secrets " + m));

            if (previousName is not null && !string.Equals(previousName, candidate.Name, StringComparison.Ordinal))
            {
                policyManager.RenameServerPolicies(previousName, candidate.Name);
            }

            List<McpServerConfig> nextConfigs;
            ManagedServer target;
            lock (stateGate)
            {
                if (existingServer is not null)
                {
                    existingServer.Config = candidate;
                    target = existingServer;
                }
                else
                {
                    target = new ManagedServer(candidate);
                    servers.Add(target);
                }
                nextConfigs = servers.Select(s => s.Config.Clone()).ToList();
            }

            settingsStore.SaveMcpSettings(new McpSettings
            {
                Servers = nextConfigs,
                ToolPolicies = policyManager.ExportSavedPolicies()
            });

            NotifyChanged(toolsChanged: true);

            if (candidate.Enabled)
            {
                await StartServerAsync(serverId, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await StopServerAsync(serverId).ConfigureAwait(false);
            }

            return new McpServerSaveResult(true, serverId, McpValidationErrorKind.None, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.Cryptography.CryptographicException or PlatformNotSupportedException)
        {
            log($"Failed to save MCP server '{candidate.Name}' ({ex.GetType().Name}).");
            return new McpServerSaveResult(false, null, McpValidationErrorKind.None, ex.GetType().Name);
        }
    }

    public async Task SetServerEnabledAsync(string serverId, bool enabled, CancellationToken cancellationToken = default)
    {
        ManagedServer? server = FindServer(serverId);
        if (server is null) return;

        List<McpServerConfig> nextConfigs;
        lock (stateGate)
        {
            server.Config.Enabled = enabled;
            nextConfigs = servers.Select(s => s.Config.Clone()).ToList();
        }

        settingsStore.SaveMcpSettings(new McpSettings
        {
            Servers = nextConfigs,
            ToolPolicies = policyManager.ExportSavedPolicies()
        });

        NotifyChanged(toolsChanged: false);

        if (enabled)
            await StartServerAsync(serverId, cancellationToken).ConfigureAwait(false);
        else
            await StopServerAsync(serverId).ConfigureAwait(false);
    }

    public async Task DeleteServerAsync(string serverId)
    {
        ManagedServer? server = FindServer(serverId);
        if (server is null) return;

        string serverName = server.Config.Name;
        await StopServerAsync(serverId).ConfigureAwait(false);

        List<McpServerConfig> nextConfigs;
        lock (stateGate)
        {
            servers.Remove(server);
            nextConfigs = servers.Select(s => s.Config.Clone()).ToList();
        }

        policyManager.RemoveServerPolicies(serverName);
        secretsStore.DeleteMcpServerSecrets(serverId, m => log("Secrets " + m));
        settingsStore.SaveMcpSettings(new McpSettings
        {
            Servers = nextConfigs,
            ToolPolicies = policyManager.ExportSavedPolicies()
        });

        NotifyChanged(toolsChanged: true);
    }

    public void SetToolPolicy(string qualifiedToolName, McpToolPolicy policy)
    {
        if (string.IsNullOrWhiteSpace(qualifiedToolName))
            return;

        policyManager.SetPolicy(qualifiedToolName, policy);

        // Only persist settings.json when policy is Ask or Deny; AllowForSession is memory-only (U4 §2).
        if (policy != McpToolPolicy.AllowForSession)
        {
            List<McpServerConfig> currentConfigs;
            lock (stateGate) currentConfigs = servers.Select(s => s.Config.Clone()).ToList();

            settingsStore.SaveMcpSettings(new McpSettings
            {
                Servers = currentConfigs,
                ToolPolicies = policyManager.ExportSavedPolicies()
            });
        }

        NotifyChanged(toolsChanged: true);
    }

    public void CancelPendingApprovalsForConversation(string conversationId) =>
        approvalGate.CancelForConversation(conversationId);

    public async Task<ToolResultPayload> CallToolAsync(
        ToolCallPayload request,
        string personaDisplayName,
        CancellationToken cancellationToken = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Name))
        {
            return new ToolResultPayload
            {
                Status = ToolResultStatus.Failed,
                Reason = "invalid_tool_name"
            };
        }

        string qualifiedName = request.Name.Trim();
        DiscoveredTool? targetTool;
        McpClient? client;
        string serverId;
        lock (stateGate)
        {
            targetTool = null;
            client = null;
            serverId = string.Empty;
            foreach (ManagedServer srv in servers)
            {
                if (srv.RunState != McpServerRunState.Running || srv.Client is null)
                    continue;
                DiscoveredTool? found = srv.Tools.FirstOrDefault(t =>
                    string.Equals(t.QualifiedName, qualifiedName, StringComparison.Ordinal));
                if (found is not null)
                {
                    targetTool = found;
                    client = srv.Client;
                    serverId = srv.Config.Id;
                    break;
                }
            }
        }

        if (targetTool is null || client is null)
        {
            return new ToolResultPayload
            {
                Status = ToolResultStatus.Failed,
                Reason = "tool_not_found"
            };
        }

        McpToolPolicy policy = policyManager.ResolvePolicy(targetTool.QualifiedName, targetTool.ReadOnlyHint);
        if (policy == McpToolPolicy.Deny)
        {
            log($"Denied MCP tool '{targetTool.QualifiedName}' by policy.");
            return new ToolResultPayload
            {
                Status = ToolResultStatus.Denied,
                Reason = "policy_denied"
            };
        }

        if (!TryParseArgumentsJson(request.ArgumentsJson, out Dictionary<string, object?> arguments))
        {
            return new ToolResultPayload
            {
                Status = ToolResultStatus.Failed,
                Reason = "invalid_arguments"
            };
        }

        if (policy == McpToolPolicy.Ask)
        {
            McpToolApprovalOutcome outcome = await approvalGate.RequestApprovalAsync(
                request.ConversationId ?? string.Empty,
                personaDisplayName,
                targetTool.QualifiedName,
                request.ArgumentsJson,
                cancellationToken).ConfigureAwait(false);

            if (outcome != McpToolApprovalOutcome.Allowed)
            {
                string reason = outcome switch
                {
                    McpToolApprovalOutcome.TimedOut => "approval_timeout",
                    McpToolApprovalOutcome.Cancelled => "cancelled",
                    _ => "user_denied"
                };
                log($"MCP tool '{targetTool.QualifiedName}' not approved ({reason}).");
                return new ToolResultPayload
                {
                    Status = ToolResultStatus.Denied,
                    Reason = reason
                };
            }
        }

        // Re-verify the server client is still active after waiting for approval.
        McpClient? liveClient;
        lock (stateGate)
        {
            ManagedServer? srv = servers.FirstOrDefault(s => string.Equals(s.Config.Id, serverId, StringComparison.Ordinal));
            liveClient = srv is { RunState: McpServerRunState.Running } ? srv.Client : null;
        }
        if (liveClient is null)
        {
            return new ToolResultPayload
            {
                Status = ToolResultStatus.Failed,
                Reason = "server_stopped"
            };
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(toolCallTimeout);

        try
        {
            log($"Calling MCP tool '{targetTool.QualifiedName}'.");
            CallToolResult callResult = await liveClient.CallToolAsync(
                targetTool.OriginalName,
                arguments,
                progress: null,
                options: null,
                cancellationToken: timeoutCts.Token).ConfigureAwait(false);

            string text = McpToolResultFormatter.ExtractText(callResult);
            if (callResult.IsError == true)
            {
                log($"MCP tool '{targetTool.QualifiedName}' returned isError=true.");
                return new ToolResultPayload
                {
                    Status = ToolResultStatus.Failed,
                    Text = text,
                    Reason = "tool_error"
                };
            }

            return new ToolResultPayload
            {
                Status = ToolResultStatus.Ok,
                Text = text
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new ToolResultPayload
            {
                Status = ToolResultStatus.Denied,
                Reason = "cancelled"
            };
        }
        catch (OperationCanceledException)
        {
            log($"MCP tool '{targetTool.QualifiedName}' timed out after {toolCallTimeout.TotalSeconds:0.#} s.");
            return new ToolResultPayload
            {
                Status = ToolResultStatus.Timeout,
                Reason = "timeout"
            };
        }
        catch (Exception ex) when (ex is McpException or IOException or InvalidOperationException or ObjectDisposedException)
        {
            string safeMessage = RedactAllSecrets(ex.Message);
            log($"MCP tool '{targetTool.QualifiedName}' failed ({ex.GetType().Name}): {safeMessage}");
            return new ToolResultPayload
            {
                Status = ToolResultStatus.Failed,
                Text = McpToolResultFormatter.Truncate(safeMessage),
                Reason = "server_error"
            };
        }
    }

    internal static bool TryParseArgumentsJson(string? argumentsJson, out Dictionary<string, object?> arguments)
    {
        arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(argumentsJson))
            return true;

        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                arguments[prop.Name] = prop.Value.Clone();
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task<bool> StartServerLockedAsync(ManagedServer server, CancellationToken cancellationToken)
    {
        await StopServerLockedAsync(server, McpServerRunState.Stopped, lastError: null, notify: false).ConfigureAwait(false);

        McpServerConfig config;
        int generation;
        lock (stateGate)
        {
            config = server.Config.Clone();
            server.Generation++;
            generation = server.Generation;
            server.StoppingIntentionally = false;
            server.RunState = McpServerRunState.Starting;
            server.LastError = null;
            server.Tools.Clear();
        }
        NotifyChanged(toolsChanged: false);

        // Re-validate command and arguments immediately before launch (U4 §1).
        McpValidationResult cmdValidation = McpCommandValidator.ValidateCommand(config.Command);
        McpValidationResult argsValidation = McpCommandValidator.ValidateArguments(config.Args);
        if (!cmdValidation.IsValid || !argsValidation.IsValid)
        {
            string reason = "コマンドまたは引数に使えない文字が含まれています。";
            log($"Refused to launch MCP server '{config.Name}': forbidden command/argument characters.");
            lock (stateGate)
            {
                server.RunState = McpServerRunState.Error;
                server.LastError = reason;
            }
            NotifyChanged(toolsChanged: true);
            return false;
        }

        // Load secret env values from DPAPI secrets.dat (never logged).
        SecretLoadStatus secretStatus = secretsStore.TryLoadMcpEnvValues(
            config.Id,
            config.EnvNames,
            out Dictionary<string, string> secretEnvValues,
            m => log("Secrets " + m));

        if (secretStatus == SecretLoadStatus.Corrupted && config.EnvNames.Count > 0)
        {
            log($"MCP server '{config.Name}' could not decrypt secrets.dat.");
            lock (stateGate)
            {
                server.RunState = McpServerRunState.Error;
                server.LastError = "保存した秘密の値を読めませんでした。設定し直してください。";
            }
            NotifyChanged(toolsChanged: true);
            return false;
        }

        string[] secretsToRedact = secretEnvValues.Values.Where(v => !string.IsNullOrWhiteSpace(v)).ToArray();
        var envDict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        // Do not leak Serene's Gemini API key into third-party MCP servers unless explicitly configured.
        if (!config.EnvNames.Any(n => string.Equals(n, GeminiModelProvider.ApiKeyEnvironmentVariable, StringComparison.OrdinalIgnoreCase)))
        {
            envDict[GeminiModelProvider.ApiKeyEnvironmentVariable] = null;
        }

        foreach (KeyValuePair<string, string> kv in secretEnvValues)
        {
            envDict[kv.Key] = kv.Value;
        }

        var transportOptions = new StdioClientTransportOptions
        {
            Name = config.Name,
            Command = config.Command,
            Arguments = config.Args.ToList(),
            InheritEnvironmentVariables = true,
            EnvironmentVariables = envDict,
            ShutdownTimeout = shutdownTimeout,
            StandardErrorLines = line =>
            {
                if (string.IsNullOrWhiteSpace(line)) return;
                string safe = RedactValues(line, secretsToRedact);
                log($"McpStdErr[{config.Name}] {safe}");
            }
        };

        // Pass loggerFactory: null so SDK Trace logs never write command arguments (U4 §1).
        var transport = new StdioClientTransport(transportOptions, loggerFactory: null);
        var clientOptions = new McpClientOptions
        {
            ClientInfo = new Implementation { Name = "Serene", Version = "1.0" },
            InitializationTimeout = startupTimeout,
            DiscoverProbeTimeout = startupTimeout < DiscoverProbeTimeout ? startupTimeout : DiscoverProbeTimeout
        };

        using var startCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        startCts.CancelAfter(startupTimeout);

        McpClient? client = null;
        try
        {
            log($"Starting MCP server '{config.Name}'.");
            client = await McpClient.CreateAsync(
                transport,
                clientOptions,
                loggerFactory: null,
                cancellationToken: startCts.Token).ConfigureAwait(false);

            IList<McpClientTool> listedTools = await client
                .ListToolsAsync(options: null, cancellationToken: startCts.Token)
                .ConfigureAwait(false);

            var discovered = new List<DiscoveredTool>();
            foreach (McpClientTool tool in listedTools)
            {
                if (string.IsNullOrWhiteSpace(tool.Name)) continue;
                JObject? inputSchema = ParseSchemaElement(tool.JsonSchema);
                ToolAnnotations? annotations = tool.ProtocolTool?.Annotations;

                discovered.Add(new DiscoveredTool(
                    ServerId: config.Id,
                    ServerName: config.Name,
                    OriginalName: tool.Name,
                    QualifiedName: $"{config.Name}/{tool.Name}",
                    Description: tool.Description ?? string.Empty,
                    InputSchema: inputSchema,
                    ReadOnlyHint: annotations?.ReadOnlyHint,
                    DestructiveHint: annotations?.DestructiveHint));
            }

            if (Volatile.Read(ref disposed) != 0)
            {
                await SafeDisposeClientAsync(client).ConfigureAwait(false);
                return false;
            }

            lock (stateGate)
            {
                server.Client = client;
                server.Tools = discovered;
                server.RunState = McpServerRunState.Running;
                server.LastError = null;
            }

            log($"MCP server '{config.Name}' started ({discovered.Count} tools).");
            MonitorClientCompletion(server, client, generation, secretsToRedact);
            NotifyChanged(toolsChanged: true);
            return true;
        }
        catch (Exception ex)
        {
            if (client is not null)
                await SafeDisposeClientAsync(client).ConfigureAwait(false);

            string safeError = ex is OperationCanceledException && !cancellationToken.IsCancellationRequested
                ? $"起動が {startupTimeout.TotalSeconds:0.#} 秒でタイムアウトしました。"
                : SettingsStatusFormatter.SanitizeErrorMessage(RedactValues(ex.Message, secretsToRedact));

            if (string.IsNullOrWhiteSpace(safeError))
                safeError = $"起動に失敗しました ({ex.GetType().Name})。";

            log($"MCP server '{config.Name}' failed to start: {safeError}");
            lock (stateGate)
            {
                server.Client = null;
                server.Tools.Clear();
                server.RunState = McpServerRunState.Error;
                server.LastError = safeError;
            }
            NotifyChanged(toolsChanged: true);
            return false;
        }
    }

    private void MonitorClientCompletion(ManagedServer server, McpClient client, int generation, string[] secretsToRedact)
    {
        _ = Task.Run(async () =>
        {
            ClientCompletionDetails? details = null;
            try
            {
                details = await client.Completion.ConfigureAwait(false);
            }
            catch
            {
                // Completion task should not throw, guard defensively.
            }

            bool crashed = false;
            string serverName;
            lock (stateGate)
            {
                serverName = server.Config.Name;
                if (server.Generation != generation || !ReferenceEquals(server.Client, client) || server.StoppingIntentionally)
                    return;

                crashed = true;
                server.Client = null;
                server.Tools.Clear();
                server.RunState = McpServerRunState.Error;
                string? detailMsg = details?.Exception is not null
                    ? SettingsStatusFormatter.SanitizeErrorMessage(RedactValues(details.Exception.Message, secretsToRedact))
                    : null;
                server.LastError = string.IsNullOrWhiteSpace(detailMsg)
                    ? "サーバーが予期せず終了しました。"
                    : detailMsg;
            }

            if (crashed)
            {
                // Do not auto-restart; user restarts manually from C-1 (U4 §1).
                log($"MCP server '{serverName}' exited unexpectedly; not restarting automatically.");
                await SafeDisposeClientAsync(client).ConfigureAwait(false);
                NotifyChanged(toolsChanged: true);
            }
        });
    }

    private async Task StopServerLockedAsync(
        ManagedServer server,
        McpServerRunState nextState,
        string? lastError,
        bool notify = true)
    {
        McpClient? existingClient;
        bool hadToolsOrRunning;
        lock (stateGate)
        {
            existingClient = server.Client;
            hadToolsOrRunning = existingClient is not null || server.Tools.Count > 0 || server.RunState != nextState;
            server.StoppingIntentionally = true;
            server.Generation++;
            server.Client = null;
            server.Tools.Clear();
            server.RunState = nextState;
            server.LastError = lastError;
        }

        if (existingClient is not null)
        {
            log($"Stopping MCP server '{server.Config.Name}'.");
            await SafeDisposeClientAsync(existingClient).ConfigureAwait(false);
        }

        if (notify && hadToolsOrRunning)
            NotifyChanged(toolsChanged: true);
    }

    private async Task StopAllCoreOnDisposeAsync()
    {
        List<ManagedServer> snapshot;
        lock (stateGate) snapshot = servers.ToList();

        Task[] tasks = snapshot.Select(async server =>
        {
            bool acquired = false;
            try
            {
                acquired = await server.LifecycleGate.WaitAsync(shutdownTimeout).ConfigureAwait(false);
                McpClient? client;
                lock (stateGate)
                {
                    server.StoppingIntentionally = true;
                    server.Generation++;
                    client = server.Client;
                    server.Client = null;
                    server.Tools.Clear();
                    server.RunState = McpServerRunState.Stopped;
                }
                if (client is not null)
                    await SafeDisposeClientAsync(client).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort cleanup during shutdown.
            }
            finally
            {
                if (acquired) server.LifecycleGate.Release();
            }
        }).ToArray();

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static async Task SafeDisposeClientAsync(McpClient client)
    {
        try
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Process may already have exited.
        }
    }

    private ManagedServer? FindServer(string serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId)) return null;
        lock (stateGate)
        {
            return servers.FirstOrDefault(s => string.Equals(s.Config.Id, serverId, StringComparison.Ordinal));
        }
    }

    private void NotifyChanged(bool toolsChanged)
    {
        StateChanged?.Invoke();
        if (toolsChanged)
            AvailableToolsChanged?.Invoke();
    }

    private static JObject? ParseSchemaElement(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;

        try
        {
            return JObject.Parse(element.GetRawText());
        }
        catch (Newtonsoft.Json.JsonException)
        {
            return null;
        }
    }

    private string RedactAllSecrets(string? text)
    {
        IReadOnlyList<string> allSecrets = secretsStore.GetAllSecretValuesForRedaction();
        return RedactValues(text, allSecrets);
    }

    private static string RedactValues(string? text, IEnumerable<string> secrets)
    {
        string result = text ?? string.Empty;
        foreach (string secret in secrets)
        {
            if (!string.IsNullOrWhiteSpace(secret))
                result = GeminiModelProvider.RedactSecret(result, secret);
        }
        return result;
    }
}
