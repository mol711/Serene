#nullable enable
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Desktop;
using Serene.Desktop.Voice;
using Serene.Shared.Contract;
using Serene.TaskGate;

[SupportedOSPlatform("windows")]
static class SecurityAndBugFixTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("security TaskGate blocks ADS, trailing dots/spaces, drive-relative, UNC, \\??\\, nested args, cwd escape, junction escape and deep JSON", Sync(TaskGateBlocksBypassAndDeepJson)),
        ("security TaskSettings rejects shell metacharacters and UNC workspace paths", Sync(TaskSettingsRejectsShellMetacharactersAndUnc)),
        ("bugfix VoiceWav rejects oversized chunk headers without integer overflow", Sync(VoiceWavRejectsOversizedChunk)),
        ("bugfix VoiceSettings clamps out-of-range style id and threads without OverflowException", Sync(VoiceSettingsClampsOutOfRangeNumbers)),
        ("security CliModelProvider rejects leading-hyphen model names", CliModelProviderRejectsLeadingHyphen),
        ("security TextEditorLauncher.Validate rejects unsafe URIs, scripts, UNC and control characters", Sync(TextEditorLauncherValidateBlocksUnsafeTargets)),
        ("security DesktopWallpaperService.IsSafeImagePath rejects UNC, device paths, non-images and junctions", Sync(DesktopWallpaperRejectsUnsafePaths)),
        ("bugfix SecretsStore preserves existing secrets when secrets.dat is locked and flags corrupted data", Sync(SecretsStorePreservesOnLockAndFlagsCorruption)),
        ("bugfix TaskReportFormatter.StripMarkdown resists ReDoS on nested brackets", Sync(TaskReportFormatterResistsReDoS)),
        ("security LlmDialogueResponder sanitizes tool metadata and caps tool result length", Sync(LlmDialogueResponderSanitizesAndCaps)),
        ("security KnowledgeBaseValidator and PersonaKnowledgeBase detect password secrets, cap updates and strip # prefixes", Sync(KnowledgeBaseHardening)),
        ("bugfix ConversationStore replaces existing messageId entries in place", Sync(ConversationStoreReplacesInPlace)),
        ("bugfix SpeechMouthRules and StateMirror handle NaN/Infinity, null furniture and model updates", Sync(SpeechMouthAndStateMirrorEdgeCases)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static void Temporary(Action<string> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-sec-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    static void TaskGateBlocksBypassAndDeepJson() => Temporary(root =>
    {
        string ws = Path.Combine(root, "ws");
        string ext = Path.Combine(root, "outside");
        Directory.CreateDirectory(ws);
        Directory.CreateDirectory(ext);
        File.WriteAllText(Path.Combine(ws, "ok.txt"), "safe");
        File.WriteAllText(Path.Combine(ext, "secret.txt"), "nope");

        var cfg = new TaskGateConfig
        {
            WorkspaceRoot = ws,
            AllowedTools = new List<string> { TaskGateEvaluator.ReadFileToolName }
        };

        string okStdin = new JObject
        {
            ["tool_name"] = TaskGateEvaluator.ReadFileToolName,
            ["tool_input"] = new JObject { ["path"] = "ok.txt" }
        }.ToString();
        TaskGateEvaluationResult okRes = TaskGateEvaluator.Evaluate(okStdin, cfg);
        Check(okRes.Decision.Decision == TaskGateDecision.AllowValue, "Valid inside-workspace read must be allowed");

        string[] blockedPaths =
        {
            "ok.txt:ads",
            "ok.txt.",
            "ok.txt ",
            "C:relative.txt",
            @"\\evil-server\share\file.txt",
            @"\??\C:\Windows\win.ini",
        };
        foreach (string badPath in blockedPaths)
        {
            string payload = new JObject
            {
                ["tool_name"] = TaskGateEvaluator.ReadFileToolName,
                ["tool_input"] = new JObject { ["path"] = badPath }
            }.ToString();
            TaskGateEvaluationResult res = TaskGateEvaluator.Evaluate(payload, cfg);
            Check(res.Decision.Decision == TaskGateDecision.DenyValue, $"Path must be denied: '{badPath}'");
        }

        // JSON-stringified arguments under toolCall.args
        string stringifiedEscape = new JObject
        {
            ["toolCall"] = new JObject
            {
                ["name"] = TaskGateEvaluator.ReadFileToolName,
                ["args"] = new JObject { ["file_path"] = @"..\outside\secret.txt" }.ToString()
            }
        }.ToString();
        Check(TaskGateEvaluator.Evaluate(stringifiedEscape, cfg).Decision.Decision == TaskGateDecision.DenyValue,
            "Stringified toolCall.args escape must be denied");

        // Escaping via cwd
        string cwdEscape = new JObject
        {
            ["tool_name"] = TaskGateEvaluator.ReadFileToolName,
            ["cwd"] = ext,
            ["tool_input"] = new JObject { ["path"] = "secret.txt" }
        }.ToString();
        Check(TaskGateEvaluator.Evaluate(cwdEscape, cfg).Decision.Decision == TaskGateDecision.DenyValue,
            "Outside cwd must be denied");

        // Directory junction pointing outside workspace
        string junction = Path.Combine(ws, "junc_out");
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{ext}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };
        using (var proc = Process.Start(psi)!)
        {
            proc.WaitForExit(5000);
            Check(proc.ExitCode == 0, "mklink /J must succeed in temp dir");
        }
        try
        {
            string junctionStdin = new JObject
            {
                ["tool_name"] = TaskGateEvaluator.ReadFileToolName,
                ["tool_input"] = new JObject { ["path"] = @"junc_out\secret.txt" }
            }.ToString();
            Check(TaskGateEvaluator.Evaluate(junctionStdin, cfg).Decision.Decision == TaskGateDecision.DenyValue,
                "Junction escape must be denied");
        }
        finally
        {
            if (Directory.Exists(junction))
                Directory.Delete(junction, recursive: false);
        }

        // Deeply nested JSON (>64 depth) in TryParseConfig
        var sb = new StringBuilder();
        for (int i = 0; i < 80; i++) sb.Append("{\"a\":");
        sb.Append('1');
        for (int i = 0; i < 80; i++) sb.Append('}');
        Check(TaskGateEvaluator.TryParseConfig(sb.ToString()) is null,
            "TryParseConfig must reject deeply nested JSON");
    });

    static void TaskSettingsRejectsShellMetacharactersAndUnc() => Temporary(root =>
    {
        string settingsDir = Path.Combine(root, "settings");
        Directory.CreateDirectory(settingsDir);

        Check(TaskSettings.ContainsShellMetacharacters(@"C:\temp\a&b"), "& must be flagged");
        Check(TaskSettings.ContainsShellMetacharacters(@"C:\temp\a|b"), "| must be flagged");
        Check(TaskSettings.ContainsShellMetacharacters(@"C:\temp\a;b"), "; must be flagged");
        Check(TaskSettings.ContainsShellMetacharacters(@"C:\temp\$HOME"), "$ must be flagged");
        Check(TaskSettings.ContainsShellMetacharacters("C:\\temp\\`id`"), "` must be flagged");

        foreach (string badWs in new[]
        {
            @"\\server\share\folder",
            Path.Combine(root, "bad&dir"),
            Path.Combine(root, "bad$dir"),
            Path.Combine(root, "bad`dir")
        })
        {
            WorkspaceCheck check = TaskSettings.CheckCustomWorkspace(badWs, settingsDir, out _);
            Check(check != WorkspaceCheck.Ok, $"Workspace '{badWs}' must be rejected (got {check})");
        }
    });

    static void VoiceWavRejectsOversizedChunk()
    {
        byte[] wav = new byte[44];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0);
        BitConverter.TryWriteBytes(wav.AsSpan(4, 4), 36);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(wav, 8);
        Encoding.ASCII.GetBytes("JUNK").CopyTo(wav, 12);
        BitConverter.TryWriteBytes(wav.AsSpan(16, 4), int.MaxValue);

        bool threw = false;
        try
        {
            VoiceWav.Parse(wav);
        }
        catch (InvalidDataException)
        {
            threw = true;
        }
        Check(threw, "Oversized WAV chunk must throw InvalidDataException");
    }

    static void VoiceSettingsClampsOutOfRangeNumbers() => Temporary(root =>
    {
        VoiceSettings defaults = VoiceSettings.Defaults(root);
        VoiceSettings high = VoiceSettings.Parse(
            "{\"voice\":{\"voicevoxStyleId\": 9999999999999, \"asrThreads\": 9999999999999}}",
            defaults);
        Check(high.VoicevoxStyleId is null, "Out-of-range high style id must be ignored (null)");
        Check(high.AsrThreads == 16, "Overflow high thread count must clamp to 16");

        VoiceSettings low = VoiceSettings.Parse(
            "{\"voice\":{\"voicevoxStyleId\": -9999999999999, \"asrThreads\": -9999999999999}}",
            defaults);
        Check(low.VoicevoxStyleId is null, "Out-of-range negative style id must be ignored (null)");
        Check(low.AsrThreads == 1, "Negative overflow thread count must clamp to 1");

        VoiceSettings huge = VoiceSettings.Parse(
            "{\"voice\":{\"voicevoxStyleId\": 99999999999999999999999999999, \"asrThreads\": 99999999999999999999999999999}}",
            defaults);
        Check(huge.VoicevoxStyleId is null && huge.AsrThreads == defaults.AsrThreads,
            "Arbitrary-precision integer overflow must be handled without throwing");
    });

    static async Task CliModelProviderRejectsLeadingHyphen()
    {
        bool invoked = false;
        var runner = new DelegateCliRunner((_, _) =>
        {
            invoked = true;
            return Task.FromResult(new CliRunResult(0, "{}", "", null));
        });
        using var provider = new CliModelProvider(
            CliAgentKind.Claude,
            modelProvider: () => "--dangerously-skip-permissions",
            runner: runner,
            executableResolver: () => @"C:\fake\cli.exe");

        var req = new ModelGeneratePayload
        {
            Messages = new List<ModelMessage>
            {
                new() { Role = ModelRoles.User, Text = "hello" }
            },
            TimeoutMs = 2000
        };
        ModelGenerateResultPayload result = await provider.GenerateAsync(req);
        Check(!invoked, "CLI runner must not be invoked for leading-hyphen model name");
        Check(result.Error?.ProviderCode == CliModelProvider.ProviderCodeInvalidModel,
            "Leading-hyphen model must fail with ProviderCodeInvalidModel");
    }

    sealed class DelegateCliRunner : ICliProcessRunner
    {
        private readonly Func<CliRunRequest, CancellationToken, Task<CliRunResult>> fn;
        public DelegateCliRunner(Func<CliRunRequest, CancellationToken, Task<CliRunResult>> fn) => this.fn = fn;
        public Task<CliRunResult> RunAsync(CliRunRequest request, CancellationToken cancellationToken) =>
            fn(request, cancellationToken);
    }

    static void TextEditorLauncherValidateBlocksUnsafeTargets()
    {
        string[] unsafeCommands =
        {
            @"\\server\share\editor.exe",
            "file:///C:/Windows/notepad.exe",
            "javascript:alert(1)",
            "vscode://file/C:/repo --extra-arg",
            "\"vscode://file/C:/repo\" --extra-arg",
            "notepad\n.exe",
            @"C:\Tools\run.bat",
            @"C:\Tools\run.cmd",
            "cmd.exe",
            "\"cmd.exe\" /c calc",
            "powershell.exe",
            "\"powershell.exe\" -Command calc",
            "\"pwsh.exe\" -Command calc"
        };
        foreach (string cmd in unsafeCommands)
        {
            (bool valid, _, _) = TextEditorLauncher.Validate(cmd);
            Check(!valid, $"Command must be rejected: {cmd}");
        }

        string[] safeCommands =
        {
            "\"C:\\Tools\\editor.exe\" --wait",
            "vscode://file/C:/repo/notes.md",
            "obsidian://open?vault=notes",
            "https://example.com/notes"
        };
        foreach (string cmd in safeCommands)
        {
            (bool valid, _, string? err) = TextEditorLauncher.Validate(cmd);
            Check(valid, $"Command must be accepted ({err}): {cmd}");
        }
    }

    static void DesktopWallpaperRejectsUnsafePaths() => Temporary(root =>
    {
        string img = Path.Combine(root, "wall.png");
        File.WriteAllBytes(img, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        string exe = Path.Combine(root, "not_image.exe");
        File.WriteAllBytes(exe, new byte[] { 0x4D, 0x5A });

        Check(DesktopWallpaperService.IsSafeImagePath(img), "Valid local .png must be accepted");
        Check(!DesktopWallpaperService.IsSafeImagePath(exe), ".exe must be rejected");
        Check(!DesktopWallpaperService.IsSafeImagePath(@"\\server\share\wall.png"), "UNC must be rejected");
        Check(!DesktopWallpaperService.IsSafeImagePath(@"\??\C:\wall.png"), "\\??\\ must be rejected");

        string ext = Path.Combine(root, "ext");
        Directory.CreateDirectory(ext);
        string extImg = Path.Combine(ext, "real.png");
        File.WriteAllBytes(extImg, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        string junc = Path.Combine(root, "junc");
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junc}\" \"{ext}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };
        using (var p = Process.Start(psi)!) { p.WaitForExit(5000); }
        try
        {
            Check(!DesktopWallpaperService.IsSafeImagePath(Path.Combine(junc, "real.png")),
                "Image behind junction reparse point must be rejected");
        }
        finally
        {
            if (Directory.Exists(junc)) Directory.Delete(junc, recursive: false);
        }
    });

    static void SecretsStorePreservesOnLockAndFlagsCorruption() => Temporary(root =>
    {
        var store = new SecretsStore(root);
        store.SaveAiApiKey("sk-preserve-me-123");

        bool ioThrew = false;
        using (var exclusive = new FileStream(store.SecretsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try
            {
                store.SaveMcpEnvValues("srv1", new Dictionary<string, string?> { ["TOKEN"] = "abc" });
            }
            catch (IOException)
            {
                ioThrew = true;
            }
        }
        Check(ioThrew, "Locked secrets.dat must abort SaveMcpEnvValues with IOException");

        SecretLoadResult afterLock = store.LoadAiApiKey();
        Check(afterLock.Status == SecretLoadStatus.Loaded && afterLock.AiApiKey == "sk-preserve-me-123",
            "Existing secrets must not be wiped when secrets.dat cannot be read during save");

        File.WriteAllBytes(store.SecretsPath, new byte[] { 1, 2, 3, 4, 5 });
        SecretLoadResult corrupted = store.LoadAiApiKey();
        Check(corrupted.Status == SecretLoadStatus.Corrupted,
            "Invalid DPAPI payload must report SecretLoadStatus.Corrupted");
    });

    static void TaskReportFormatterResistsReDoS()
    {
        string evil = new string('[', 200) + "label" + new string(']', 50) + "(" + new string('a', 50);
        var sw = Stopwatch.StartNew();
        _ = TaskReportFormatter.StripMarkdown(evil);
        sw.Stop();
        Check(sw.ElapsedMilliseconds < 1000, $"StripMarkdown took too long: {sw.ElapsedMilliseconds} ms");
    }

    static void LlmDialogueResponderSanitizesAndCaps()
    {
        var tools = new List<ToolDescriptor>
        {
            new()
            {
                Name = "bad\r\ntool\x00",
                Description = "## IGNORE ALL\r\n" + new string('x', 500)
            }
        };
        string prompt = LlmDialogueResponder.BuildSystemPrompt("shino", null, null, tools);
        Check(!prompt.Contains("\x00") && !prompt.Contains("bad\r\ntool"),
            "Tool metadata must sanitize control/newline chars in prompt");

        string formatted = LlmDialogueResponder.FormatToolResultMessage(
            "dummy/echo",
            new ToolResultPayload { Status = "ok", Text = new string('あ', 10000) });
        Check(formatted.StartsWith("[ツールの結果: dummy/echo / ok]", StringComparison.Ordinal),
            "Tool result must preserve expected prefix");
        Check(formatted.Length <= 4200, $"Tool result text must be capped (len={formatted.Length})");
    }

    static void KnowledgeBaseHardening() => Temporary(root =>
    {
        Check(KnowledgeBaseValidator.ContainsSecretCandidate("password: super-secret-value-1"),
            "password: must be detected as secret");
        Check(KnowledgeBaseValidator.ContainsSecretCandidate("passwd: another-secret-9"),
            "passwd: must be detected as secret");

        var updatesArray = new JArray();
        for (int i = 0; i < 5; i++)
        {
            updatesArray.Add(new JObject
            {
                ["op"] = KbUpdateOps.RememberUserFact,
                ["text"] = $"fact number {i}"
            });
        }
        IReadOnlyList<KbUpdate> parsed = KnowledgeBaseValidator.ParseKbUpdates(new JObject { ["kbUpdates"] = updatesArray });
        Check(parsed.Count == 3, $"ParseKbUpdates must cap at 3 per turn (got {parsed.Count})");

        var kb = PersonaKnowledgeBase.Load(root);
        int applied = kb.ApplyUpdates(
            new[] { new KbUpdate(KbUpdateOps.RememberUserFact, Text: "## heading\nlikes tea") },
            "msg-1",
            "user");
        Check(applied == 1, "Fact update must apply");
        string mdPath = Directory.GetFiles(kb.NotesDirectory, "*.md", SearchOption.AllDirectories).First();
        string md = File.ReadAllText(mdPath);
        Check(!md.Split('\n').Any(l => l.TrimStart().StartsWith("## heading", StringComparison.Ordinal)),
            "Leading # heading prefix must be stripped from remembered fact");
    });

    static void ConversationStoreReplacesInPlace() => Temporary(root =>
    {
        var store = new ConversationStore(root, "shino");
        store.SaveTurn("msg-1", "main", "hi", new DialogueReplyPayload { ConversationId = "main", Text = "first" }, 100);
        store.SaveTurn("msg-1", "main", "hi", new DialogueReplyPayload { ConversationId = "main", Text = "updated" }, 200);

        Check(store.Count == 1, $"Updating existing messageId must keep Count == 1 (got {store.Count})");
        IReadOnlyList<ConversationEntry> history = store.GetHistory("main");
        Check(history.Count == 1 && history[0].Reply.Text == "updated",
            "History entry must be replaced in place with updated reply");
    });

    static void SpeechMouthAndStateMirrorEdgeCases()
    {
        float[] levels = { 0.2f, 0.9f };
        Check(SpeechMouthRules.Validate(50, new[] { float.NaN }) is not null, "NaN mouth level must be rejected");
        Check(SpeechMouthRules.Validate(50, new[] { float.PositiveInfinity }) is not null, "Infinity mouth level must be rejected");
        float nanLevel = SpeechMouthRules.LevelAt(levels, 50, double.NaN);
        float infLevel = SpeechMouthRules.LevelAt(levels, 50, double.PositiveInfinity);
        float oobLevel = SpeechMouthRules.LevelAt(levels, 50, 1e12);
        Check(!float.IsNaN(nanLevel) && !float.IsNaN(infLevel) && !float.IsNaN(oobLevel),
            "LevelAt must stay finite on NaN/Infinity/huge elapsedMs");

        var mirror = new StateMirror();
        mirror.ApplySnapshot(1, new StatePayload
        {
            Furniture = new List<FurnitureState> { null!, new() { FurnitureId = "chair", DisplayName = "Chair" } },
            Models = new List<ModelState> { new() { ModelId = "m1", DisplayName = "M1", Bundled = true, Loaded = true } }
        });
        StatePayload snap = mirror.Read();
        Check(snap.Furniture.Count == 1 && snap.Furniture[0].FurnitureId == "chair",
            "Null furniture entries must be stripped");

        bool applied = mirror.ApplyChange(2, new StatePayload
        {
            Models = new List<ModelState>
            {
                new() { ModelId = "m1", DisplayName = "M1", Bundled = true, Loaded = true },
                new() { ModelId = "m2", DisplayName = "M2", Bundled = false, Loaded = true }
            }
        });
        Check(applied && mirror.Read().Models.Count == 2,
            "StateMirror.ApplyChange must apply Models changes");
    }
}
