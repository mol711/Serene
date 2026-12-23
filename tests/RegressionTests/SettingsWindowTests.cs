using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Desktop;
using Serene.Shared.Contract;

// U1 headless regression tests:
// - settings.json version 1 -> 2 migration and preservation of existing & unknown keys
// - SettingsStatusFormatter S-1..S-6 text & tone across connected, disconnected and error states
// - API key redaction in S-6 recent error sanitization
// - Strings/Settings.ja.json loading & fallback
// - RuntimeLinkServer peerContractVersion tracking and AgentRuntime manual restart status transition
[SupportedOSPlatform("windows")]
static class SettingsWindowTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("u1 settings.json without settingsVersion upgrades to version 2 preserving existing and unknown keys", Sync(SettingsVersionMigrationAndUnknownKeyPreservation)),
        ("u1 settings status formatter returns expected text and tone for connected, disconnected and error states", Sync(StatusFormatterStatesAndTones)),
        ("u1 settings error sanitizer redacts secrets and keeps recent error text short and single-line", Sync(ErrorSanitizerRedactsSecrets)),
        ("u1 settings strings shipped JSON loads cleanly and falls back safely on missing or broken files", Sync(SettingsStringsShippedAndFallbacks)),
        ("u1 RuntimeLinkServer exposes Unity peer contractVersion while connected and clears on disconnect", RuntimeLinkPeerContractVersionTracking),
        ("u1 AgentRuntime manual Restart transitions through Reconnecting back to Ready", AgentRuntimeManualRestartTransitionsThroughReconnecting),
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
        string directory = Path.Combine(parent, "serene-u1-tests-" + Guid.NewGuid().ToString("N"));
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
        string directory = Path.Combine(parent, "serene-u1-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { await action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    static void SettingsVersionMigrationAndUnknownKeyPreservation() => Temporary(dir =>
    {
        var store = new SettingsStore(dir);
        string settingsPath = Path.Combine(dir, "settings.json");
        var logs = new List<string>();

        // 1. Missing settings.json -> treated as version 1, MigrateToCurrentVersion does not create a file.
        Check(store.LoadSettingsVersion(logs.Add) == SettingsStore.LegacyVersion);
        Check(!store.MigrateToCurrentVersion(logs.Add));
        Check(!File.Exists(settingsPath));

        // 2. Legacy settings.json (no settingsVersion) with existing keys + unknown future keys (U2-U4).
        File.WriteAllText(settingsPath, """
            {
              "ImagePath": "C:/pictures/legacy.png",
              "personaId": "shino",
              "modelPersonas": {
                "sendagaya-shino": "mogana",
                "custom-vrm": "shino"
              },
              "aiProvider": {
                "kind": "openai_compatible",
                "model": "llama3"
              },
              "mcpServers": [
                { "name": "demo", "enabled": true }
              ],
              "futureFlag": true
            }
            """, new UTF8Encoding(false));

        Check(store.LoadSettingsVersion(logs.Add) == 1, "Missing settingsVersion must be treated as version 1");
        Check(store.MigrateToCurrentVersion(logs.Add), "Legacy settings.json must migrate to version 2");
        Check(store.LoadSettingsVersion(logs.Add) == 2, "Migrated settings.json must report version 2");

        // Second migration call is a no-op.
        Check(!store.MigrateToCurrentVersion(logs.Add), "Already version 2 settings.json must not migrate again");

        // Verify all existing keys and unknown keys survived migration intact.
        JObject migrated = JObject.Parse(File.ReadAllText(settingsPath, Encoding.UTF8));
        Check((int)migrated["settingsVersion"]! == 2);
        Check((string)migrated["ImagePath"]! == "C:/pictures/legacy.png");
        Check((string)migrated["personaId"]! == "shino");
        Check((string)migrated["modelPersonas"]!["sendagaya-shino"]! == "mogana");
        Check((string)migrated["modelPersonas"]!["custom-vrm"]! == "shino");
        Check((string)migrated["aiProvider"]!["kind"]! == "openai_compatible");
        Check((string)migrated["aiProvider"]!["model"]! == "llama3");
        Check(((JArray)migrated["mcpServers"]!).Count == 1);
        Check((bool)migrated["futureFlag"]! == true);

        // PersonaResolver still resolves identically after migration.
        PersonaResolver resolver = store.LoadPersonaResolver();
        Check(resolver.FallbackPersonaId == "shino");
        Check(resolver.ResolveForModel("sendagaya-shino") == "mogana");
        Check(resolver.ResolveForModel("custom-vrm") == "shino");
        Check(resolver.ResolveForModel("mogana") == "mogana");

        // 3. Direct SaveImagePath on legacy settings.json without prior migration also writes settingsVersion: 2 and preserves keys.
        File.WriteAllText(settingsPath, """
            {
              "personaId": "shino",
              "modelPersonas": { "alt": "mogana" },
              "unknownNumber": 99
            }
            """, new UTF8Encoding(false));
        store.SaveImagePath("C:/pictures/updated.png");
        JObject afterSave = JObject.Parse(File.ReadAllText(settingsPath, Encoding.UTF8));
        Check((int)afterSave["settingsVersion"]! == 2);
        Check((string)afterSave["ImagePath"]! == "C:/pictures/updated.png");
        Check((string)afterSave["personaId"]! == "shino");
        Check((string)afterSave["modelPersonas"]!["alt"]! == "mogana");
        Check((int)afterSave["unknownNumber"]! == 99);

        // 4. Higher future version (e.g. 3) is preserved without downgrading.
        File.WriteAllText(settingsPath, """{"settingsVersion":3,"futureOnly":"keep"}""", new UTF8Encoding(false));
        Check(store.LoadSettingsVersion() == 3);
        Check(!store.MigrateToCurrentVersion());
        store.SaveImagePath("C:/pictures/future.png");
        JObject futureSaved = JObject.Parse(File.ReadAllText(settingsPath, Encoding.UTF8));
        Check((int)futureSaved["settingsVersion"]! == 3, "SaveImagePath must not downgrade a newer settingsVersion");
        Check((string)futureSaved["futureOnly"]! == "keep");

        // 5. Corrupt JSON does not throw or overwrite the broken file.
        File.WriteAllText(settingsPath, "{corrupt", new UTF8Encoding(false));
        Check(!store.MigrateToCurrentVersion());
        Check(File.ReadAllText(settingsPath, Encoding.UTF8) == "{corrupt");
    });

    static void StatusFormatterStatesAndTones()
    {
        SettingsStrings s = SettingsStrings.Default;

        // S-1: Agent status -> text and tone (Ok / Warning / Error).
        Check(SettingsStatusFormatter.FormatAgent(AgentSessionStatus.Ready, s) == new StatusRowPresentation("接続中", StatusTone.Ok));
        Check(SettingsStatusFormatter.FormatAgent(AgentSessionStatus.Starting, s) == new StatusRowPresentation("起動中", StatusTone.Warning));
        Check(SettingsStatusFormatter.FormatAgent(AgentSessionStatus.Reconnecting, s) == new StatusRowPresentation("再起動中", StatusTone.Warning));
        Check(SettingsStatusFormatter.FormatAgent(AgentSessionStatus.Stopped, s) == new StatusRowPresentation("停止", StatusTone.Error));
        Check(SettingsStatusFormatter.FormatAgent(AgentSessionStatus.Failed, s) == new StatusRowPresentation("停止（起動失敗）", StatusTone.Error));
        Check(SettingsStatusFormatter.FormatAgent(AgentSessionStatus.VersionMismatch, s) == new StatusRowPresentation("版不一致", StatusTone.Error));

        // S-2: Unity connected (with and without version) & disconnected.
        Check(SettingsStatusFormatter.FormatUnity(true, "1.2", s) == new StatusRowPresentation("接続中・1.2", StatusTone.Ok));
        Check(SettingsStatusFormatter.FormatUnity(true, null, s) == new StatusRowPresentation("接続中", StatusTone.Ok));
        Check(SettingsStatusFormatter.FormatUnity(false, "1.2", s) == new StatusRowPresentation("停止", StatusTone.Neutral));

        // S-3: AI connection normal vs last generation failed (red / Error).
        Check(SettingsStatusFormatter.FormatAiConnection("Gemini", "gemini-3.5-flash-lite", false, s) ==
            new StatusRowPresentation("Gemini / gemini-3.5-flash-lite", StatusTone.Ok));
        Check(SettingsStatusFormatter.FormatAiConnection("Gemini", "gemini-3.5-flash-lite", true, s) ==
            new StatusRowPresentation("Gemini / gemini-3.5-flash-lite（最後の生成に失敗）", StatusTone.Error));

        // S-4: MCP servers unconfigured / all running / partial stopped (yellow / Warning).
        Check(SettingsStatusFormatter.FormatMcpServers(0, 0, s) == new StatusRowPresentation("MCP は未設定", StatusTone.Neutral));
        Check(SettingsStatusFormatter.FormatMcpServers(2, 2, s) == new StatusRowPresentation("2 件中 2 件起動中", StatusTone.Ok));
        Check(SettingsStatusFormatter.FormatMcpServers(2, 1, s) == new StatusRowPresentation("2 件中 1 件起動中", StatusTone.Warning));
        Check(SettingsStatusFormatter.FormatMcpServers(2, 0, s) == new StatusRowPresentation("2 件中 0 件起動中", StatusTone.Warning));

        // S-5: Persona & model display name resolution.
        Check(SettingsStatusFormatter.FormatPersonaAndModel("もがな", "mogana", s) == new StatusRowPresentation("もがな / もがな", StatusTone.Neutral));
        Check(SettingsStatusFormatter.FormatPersonaAndModel("シノ", "sendagaya-shino", s) == new StatusRowPresentation("シノ / 千駄ヶ谷 篠", StatusTone.Neutral));
        Check(SettingsStatusFormatter.FormatPersonaAndModel("ルナ", "custom-vrm", s) == new StatusRowPresentation("ルナ / custom-vrm", StatusTone.Neutral));
        Check(SettingsStatusFormatter.FormatPersonaAndModel("もがな", null, s) == new StatusRowPresentation("もがな / 未接続", StatusTone.Neutral));

        // S-6: Recent error absent vs present.
        Check(SettingsStatusFormatter.FormatLastError(null, s) == new StatusRowPresentation("なし", StatusTone.Neutral));
        var timestamp = new DateTimeOffset(2026, 12, 8, 9, 5, 3, TimeSpan.FromHours(9));
        StatusRowPresentation errRow = SettingsStatusFormatter.FormatLastError(new RecentStatusError(timestamp, "3D 表示との接続が切れました。"), s);
        Check(errRow.Tone == StatusTone.Error);
        Check(errRow.Text.Contains("3D 表示との接続が切れました。", StringComparison.Ordinal));
        Check(errRow.Text.Contains(timestamp.ToLocalTime().ToString("HH:mm:ss"), StringComparison.Ordinal));

        // Full snapshot formatting combines all 6 rows consistently.
        var fullInput = new SettingsStatusInput(
            AgentStatus: AgentSessionStatus.Ready,
            UnityConnected: true,
            UnityContractVersion: "1.2",
            AiProviderName: "Gemini",
            AiModelName: "gemini-3.5-flash-lite",
            LastGenerationFailed: false,
            McpTotalCount: 0,
            McpRunningCount: 0,
            PersonaDisplayName: "もがな",
            ModelId: "mogana",
            LastError: null);
        SettingsStatusPresentation full = SettingsStatusFormatter.Format(fullInput, s);
        Check(full.Agent.Tone == StatusTone.Ok && full.Agent.Text == "接続中");
        Check(full.Unity.Tone == StatusTone.Ok && full.Unity.Text == "接続中・1.2");
        Check(full.AiConnection.Tone == StatusTone.Ok && full.AiConnection.Text == "Gemini / gemini-3.5-flash-lite");
        Check(full.McpServers.Tone == StatusTone.Neutral && full.McpServers.Text == "MCP は未設定");
        Check(full.PersonaAndModel.Text == "もがな / もがな");
        Check(full.LastError.Tone == StatusTone.Neutral && full.LastError.Text == "なし");
    }

    static void ErrorSanitizerRedactsSecrets()
    {
        const string fakeKey = "AIzaSySecretKeyForU1Test1234567890";
        string raw = $"Auth failed with key {fakeKey}\r\nsecond line";
        string sanitized = SettingsStatusFormatter.SanitizeErrorMessage(raw, fakeKey);
        Check(!sanitized.Contains(fakeKey, StringComparison.Ordinal), "Sanitized error must never contain API key");
        Check(sanitized.Contains("[REDACTED]", StringComparison.Ordinal));
        Check(!sanitized.Contains('\n') && !sanitized.Contains('\r'), "Sanitized error must be single-line");

        string veryLong = new string('あ', SettingsStatusFormatter.MaxErrorMessageLength + 50);
        string truncated = SettingsStatusFormatter.SanitizeErrorMessage(veryLong);
        Check(truncated.Length == SettingsStatusFormatter.MaxErrorMessageLength);
        Check(truncated.EndsWith("…", StringComparison.Ordinal));
    }

    static void SettingsStringsShippedAndFallbacks() => Temporary(dir =>
    {
        string shippedPath = Path.Combine(AppContext.BaseDirectory, "Strings", "Settings.ja.json");
        Check(File.Exists(shippedPath), "Shipped Strings/Settings.ja.json must be copied to output: " + shippedPath);

        var warnings = new List<string>();
        SettingsStrings loaded = SettingsStrings.LoadDefault(log: warnings.Add);
        Check(warnings.Count == 0, "Loading shipped Settings.ja.json should produce no warnings: " + string.Join("; ", warnings));
        Check(loaded == SettingsStrings.Default, "Shipped Settings.ja.json values must match built-in defaults");

        // Single key override isolates the change.
        JObject json = JObject.Parse(File.ReadAllText(shippedPath, Encoding.UTF8));
        string customPath = Path.Combine(dir, "Settings.ja.json");
        json["windowTitle"] = "カスタム設定";
        File.WriteAllText(customPath, json.ToString(), new UTF8Encoding(false));
        SettingsStrings overridden = SettingsStrings.LoadFromFile(customPath);
        Check(overridden == (SettingsStrings.Default with { WindowTitle = "カスタム設定" }));

        // Missing, broken, and partial files fall back safely without throwing.
        var logs = new List<string>();
        Check(SettingsStrings.LoadFromFile(Path.Combine(dir, "missing.json"), logs.Add) == SettingsStrings.Default && logs.Count == 1);
        string brokenPath = Path.Combine(dir, "broken.json");
        File.WriteAllText(brokenPath, "{broken", Encoding.UTF8);
        Check(SettingsStrings.LoadFromFile(brokenPath, logs.Add) == SettingsStrings.Default);
        Check(SettingsStrings.LoadFromJson("[1,2,3]") == SettingsStrings.Default);

        SettingsStrings partial = SettingsStrings.LoadFromJson("""{"comingSoonMessage":"まもなく公開","navStatus":"   "}""");
        Check(partial.ComingSoonMessage == "まもなく公開");
        Check(partial.NavStatus == SettingsStrings.Default.NavStatus);
    });

    static async Task RuntimeLinkPeerContractVersionTracking()
    {
        string pipeName = "Serene.Test.U1.PeerVer." + Guid.NewGuid().ToString("N");
        await using var server = new RuntimeLinkServer(pipeName);
        var connectedSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnectedSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.ConnectionChanged += connected =>
        {
            if (connected) connectedSignal.TrySetResult(true);
            else disconnectedSignal.TrySetResult(true);
        };
        server.Start();
        Check(server.PeerContractVersion == null);

        using var clientPipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await clientPipe.ConnectAsync(5000);
        using var clientConn = new MessageConnection(clientPipe, MessageSource.Unity);
        Task clientRead = clientConn.RunAsync(_ => Task.CompletedTask);

        Envelope ack = await clientConn.RequestAsync(
            MessageTypes.Hello,
            new HelloPayload { Role = PeerRoles.Unity, ContractVersion = "1.1" },
            TimeSpan.FromSeconds(5));
        Check(ack.Type == MessageTypes.HelloAck);

        await connectedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(server.IsConnected);
        Check(server.PeerContractVersion == "1.1", $"Expected peer contractVersion '1.1', got '{server.PeerContractVersion}'");

        clientConn.Dispose();
        try { await clientRead.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }

        await disconnectedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(!server.IsConnected);
        Check(server.PeerContractVersion == null, "PeerContractVersion must be cleared on disconnect");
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

    static Task AgentRuntimeManualRestartTransitionsThroughReconnecting() => TemporaryAsync(async dir =>
    {
        var bridge = new MinimalRuntimeBridge();
        var personas = new PersonaStore(dir);
        var statuses = new ConcurrentQueue<AgentSessionStatus>();

        using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), personas);
        await using var runtime = new AgentRuntime(coordinator, inProcess: true, responderFactory: () => new DummyDialogueResponder());
        runtime.StatusChanged += statuses.Enqueue;

        runtime.Start();
        await WaitUntil(() => runtime.IsReady, "initial runtime ready");

        while (statuses.TryDequeue(out _)) { }
        runtime.Restart();
        await WaitUntil(() => runtime.IsReady && statuses.Contains(AgentSessionStatus.Ready), "restarted runtime ready");

        AgentSessionStatus[] transition = statuses.ToArray();
        int idxReconnecting = Array.IndexOf(transition, AgentSessionStatus.Reconnecting);
        int idxReady = Array.LastIndexOf(transition, AgentSessionStatus.Ready);
        Check(idxReconnecting >= 0, "Manual Restart must emit Reconnecting status for S-1 ('再起動中')");
        Check(idxReady > idxReconnecting, "Manual Restart must transition from Reconnecting to Ready ('接続中')");
    });
}
