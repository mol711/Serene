using System.Diagnostics;
using System.Text;
using Serene.Desktop;

// A9 distribution regression tests:
// - Bundled renderer\Serene.exe resolution and SERENE_RENDERER_EXE override (UI-independent).
// - Agent executable resolution: SERENE_AGENT_EXE -> adjacent Serene.Agent.exe -> agent\Serene.Agent.exe (UI-independent).
// - Publish-SereneFilter.ps1 exclusion rules (.pdb, logs, DoNotShip, settings.json, conversations.json, .env, etc.).
static class DistributionTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("a9 renderer resolver detects bundled renderer\\Serene.exe, rejects missing/folder-only and honors SERENE_RENDERER_EXE", Sync(RendererResolution)),
        ("a9 agent resolver follows SERENE_AGENT_EXE -> adjacent -> agent\\Serene.Agent.exe and handles none/adjacent/agent-only/both", Sync(AgentResolution)),
        ("a9 DesktopOptions reads SERENE_RENDERER_EXE and SERENE_AGENT_EXE from environment", Sync(DesktopOptionsReadsDistributionEnvs)),
        ("a9 publish filter excludes pdb/logs/DoNotShip/settings/conversations/env and keeps required distribution files", Sync(PublishFilterRules)),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static void Temporary(Action<string> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-a9-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    static void RendererResolution() => Temporary(dir =>
    {
        string appDir = Path.Combine(dir, "app");
        Directory.CreateDirectory(appDir);

        // 1. Neither configured path nor renderer folder exists -> null (file dialog fallback).
        Check(RendererExecutableResolver.TryResolve(configuredPath: null, baseDirectory: appDir) == null,
            "Expected null when renderer directory is absent");

        // 2. Empty renderer folder exists without Serene.exe -> null.
        string rendererDir = Path.Combine(appDir, RendererExecutableResolver.BundledSubdirectoryName);
        Directory.CreateDirectory(rendererDir);
        Check(RendererExecutableResolver.TryResolve(configuredPath: null, baseDirectory: appDir) == null,
            "Expected null when only renderer folder exists");

        // 3. A directory named Serene.exe inside renderer folder -> still null (must be a file).
        string bundledExe = Path.Combine(rendererDir, RendererExecutableResolver.ExecutableFileName);
        Directory.CreateDirectory(bundledExe);
        Check(RendererExecutableResolver.TryResolve(configuredPath: null, baseDirectory: appDir) == null,
            "Expected null when renderer\\Serene.exe is a directory");
        Directory.Delete(bundledExe);

        // 4. Actual file renderer\Serene.exe exists -> resolved automatically.
        File.WriteAllText(bundledExe, "stub-exe");
        string resolvedBundled = RendererExecutableResolver.TryResolve(configuredPath: null, baseDirectory: appDir);
        Check(string.Equals(resolvedBundled, Path.GetFullPath(bundledExe), StringComparison.OrdinalIgnoreCase),
            $"Expected bundled renderer path, got '{resolvedBundled}'");

        // 5. SERENE_RENDERER_EXE pointing to an existing file takes precedence over bundled exe.
        string overrideExe = Path.Combine(dir, "custom", "CustomRenderer.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(overrideExe)!);
        File.WriteAllText(overrideExe, "override-exe");
        string resolvedOverride = RendererExecutableResolver.TryResolve(configuredPath: "  " + overrideExe + "  ", baseDirectory: appDir);
        Check(string.Equals(resolvedOverride, Path.GetFullPath(overrideExe), StringComparison.OrdinalIgnoreCase),
            $"Expected override path, got '{resolvedOverride}'");

        // 6. SERENE_RENDERER_EXE pointing to a missing file or directory falls back to bundled exe.
        string missingOverride = Path.Combine(dir, "does-not-exist.exe");
        string fallbackFromMissing = RendererExecutableResolver.TryResolve(configuredPath: missingOverride, baseDirectory: appDir);
        Check(string.Equals(fallbackFromMissing, Path.GetFullPath(bundledExe), StringComparison.OrdinalIgnoreCase),
            "Expected fallback to bundled exe when override file is missing");

        string fallbackFromDir = RendererExecutableResolver.TryResolve(configuredPath: Path.GetDirectoryName(overrideExe), baseDirectory: appDir);
        Check(string.Equals(fallbackFromDir, Path.GetFullPath(bundledExe), StringComparison.OrdinalIgnoreCase),
            "Expected fallback to bundled exe when override points to a directory");

        // 7. When bundled exe is absent and override is missing/directory -> returns null.
        File.Delete(bundledExe);
        Check(RendererExecutableResolver.TryResolve(configuredPath: missingOverride, baseDirectory: appDir) == null);
        Check(RendererExecutableResolver.TryResolve(configuredPath: rendererDir, baseDirectory: appDir) == null);
    });

    static void AgentResolution() => Temporary(dir =>
    {
        string appDir = Path.Combine(dir, "app");
        string agentDir = Path.Combine(appDir, AgentExecutableResolver.BundledSubdirectoryName);
        string adjacentExe = Path.Combine(appDir, AgentExecutableResolver.ExecutableFileName);
        string bundledExe = Path.Combine(agentDir, AgentExecutableResolver.ExecutableFileName);
        Directory.CreateDirectory(appDir);

        // 1. None exist -> TryResolve returns null; ResolveOrDefault falls back to adjacent candidate path.
        Check(AgentExecutableResolver.TryResolve(configuredPath: null, baseDirectory: appDir) == null,
            "Expected null when neither adjacent nor agent\\Serene.Agent.exe exists");
        Check(string.Equals(
            AgentExecutableResolver.ResolveOrDefault(configuredPath: null, baseDirectory: appDir),
            Path.GetFullPath(adjacentExe),
            StringComparison.OrdinalIgnoreCase),
            "ResolveOrDefault should return adjacent candidate when none exist");

        // Empty agent\ folder and directory named Serene.Agent.exe must not be treated as valid executables.
        Directory.CreateDirectory(agentDir);
        Check(AgentExecutableResolver.TryResolve(configuredPath: null, baseDirectory: appDir) == null,
            "Expected null when only empty agent\\ folder exists");
        Directory.CreateDirectory(bundledExe);
        Check(AgentExecutableResolver.TryResolve(configuredPath: null, baseDirectory: appDir) == null,
            "Expected null when agent\\Serene.Agent.exe is a directory");
        Directory.Delete(bundledExe);

        // 2. agent\ only -> resolves to <baseDir>\agent\Serene.Agent.exe.
        File.WriteAllText(bundledExe, "stub-agent-bundled");
        string resolvedBundled = AgentExecutableResolver.TryResolve(configuredPath: null, baseDirectory: appDir);
        Check(string.Equals(resolvedBundled, Path.GetFullPath(bundledExe), StringComparison.OrdinalIgnoreCase),
            $"Expected agent\\Serene.Agent.exe when only bundled exists, got '{resolvedBundled}'");
        if (OperatingSystem.IsWindows())
        {
            Check(string.Equals(
                AgentRuntime.ResolveDefaultAgentExecutable(appDir),
                Path.GetFullPath(bundledExe),
                StringComparison.OrdinalIgnoreCase),
                "AgentRuntime.ResolveDefaultAgentExecutable should find agent\\Serene.Agent.exe");
        }

        // 3. Both adjacent and agent\ exist -> adjacent <baseDir>\Serene.Agent.exe takes precedence.
        File.WriteAllText(adjacentExe, "stub-agent-adjacent");
        string resolvedBoth = AgentExecutableResolver.TryResolve(configuredPath: null, baseDirectory: appDir);
        Check(string.Equals(resolvedBoth, Path.GetFullPath(adjacentExe), StringComparison.OrdinalIgnoreCase),
            $"Expected adjacent Serene.Agent.exe when both exist, got '{resolvedBoth}'");

        // 4. SERENE_AGENT_EXE pointing to an existing file overrides both adjacent and agent\.
        string customExe = Path.Combine(dir, "custom", "CustomAgent.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(customExe)!);
        File.WriteAllText(customExe, "stub-agent-custom");
        string resolvedCustom = AgentExecutableResolver.TryResolve(configuredPath: "  " + customExe + "  ", baseDirectory: appDir);
        Check(string.Equals(resolvedCustom, Path.GetFullPath(customExe), StringComparison.OrdinalIgnoreCase),
            $"Expected SERENE_AGENT_EXE override, got '{resolvedCustom}'");

        // Missing or directory SERENE_AGENT_EXE falls back to adjacent -> agent\.
        string missingCustom = Path.Combine(dir, "missing-agent.exe");
        Check(string.Equals(
            AgentExecutableResolver.TryResolve(configuredPath: missingCustom, baseDirectory: appDir),
            Path.GetFullPath(adjacentExe),
            StringComparison.OrdinalIgnoreCase),
            "Missing SERENE_AGENT_EXE should fall back to adjacent exe");
        Check(string.Equals(
            AgentExecutableResolver.TryResolve(configuredPath: agentDir, baseDirectory: appDir),
            Path.GetFullPath(adjacentExe),
            StringComparison.OrdinalIgnoreCase),
            "Directory SERENE_AGENT_EXE should fall back to adjacent exe");

        // 5. Adjacent only (remove agent\Serene.Agent.exe) -> resolves to adjacent <baseDir>\Serene.Agent.exe.
        File.Delete(bundledExe);
        string resolvedAdjacentOnly = AgentExecutableResolver.TryResolve(configuredPath: null, baseDirectory: appDir);
        Check(string.Equals(resolvedAdjacentOnly, Path.GetFullPath(adjacentExe), StringComparison.OrdinalIgnoreCase),
            $"Expected adjacent Serene.Agent.exe when only adjacent exists, got '{resolvedAdjacentOnly}'");

        // 6. Remove adjacent too -> missing configured path returns null from TryResolve, preserves trimmed configured path in ResolveOrDefault.
        File.Delete(adjacentExe);
        Check(AgentExecutableResolver.TryResolve(configuredPath: missingCustom, baseDirectory: appDir) == null);
        Check(AgentExecutableResolver.ResolveOrDefault(configuredPath: "  " + missingCustom + "  ", baseDirectory: appDir) == missingCustom);
    });

    static void DesktopOptionsReadsDistributionEnvs()
    {
        string rendererKey = RendererExecutableResolver.EnvironmentVariableName;
        string agentKey = AgentExecutableResolver.EnvironmentVariableName;
        string prevRenderer = Environment.GetEnvironmentVariable(rendererKey);
        string prevAgent = Environment.GetEnvironmentVariable(agentKey);
        try
        {
            Environment.SetEnvironmentVariable(rendererKey, null);
            Environment.SetEnvironmentVariable(agentKey, null);
            DesktopOptions empty = DesktopOptions.FromEnvironment();
            Check(empty.RendererExecutable == null && empty.AgentExecutable == null);

            Environment.SetEnvironmentVariable(rendererKey, @"C:\example\Serene.exe");
            Environment.SetEnvironmentVariable(agentKey, @"C:\example\Serene.Agent.exe");
            DesktopOptions configured = DesktopOptions.FromEnvironment();
            Check(configured.RendererExecutable == @"C:\example\Serene.exe");
            Check(configured.AgentExecutable == @"C:\example\Serene.Agent.exe");
        }
        finally
        {
            Environment.SetEnvironmentVariable(rendererKey, prevRenderer);
            Environment.SetEnvironmentVariable(agentKey, prevAgent);
        }
    }

    static void PublishFilterRules()
    {
        if (!OperatingSystem.IsWindows()) return;

        string filterScript = Path.Combine(AppContext.BaseDirectory, "tools", "Publish-SereneFilter.ps1");
        Check(File.Exists(filterScript), "Publish-SereneFilter.ps1 must be copied to test output: " + filterScript);

        var script = new StringBuilder();
        script.AppendLine("$ErrorActionPreference = 'Stop'");
        script.AppendLine($". '{filterScript.Replace("'", "''")}'");
        script.AppendLine("$failures = @()");
        script.AppendLine("function Assert-Case([string]$rel, [bool]$isDir, [bool]$expected) {");
        script.AppendLine("    $actual = [bool](Test-SereneExcludedRelativePath -RelativePath $rel -IsDirectory $isDir)");
        script.AppendLine("    if ($actual -ne $expected) { $script:failures += \"$rel (isDir=$isDir): expected=$expected actual=$actual\" }");
        script.AppendLine("}");

        string[] excludedFiles =
        {
            "Serene.App.pdb",
            "agent/Serene.Agent.pdb",
            "agent/session.log",
            "renderer/UnityPlayer.pdb",
            "renderer/Serene_Data/Managed/Assembly-CSharp.pdb",
            "session.log",
            "renderer/Player.log",
            "settings.json",
            "settings.json.bak",
            "conversations.json",
            "personas/mogana/conversations.json",
            ".env",
            ".env.local",
            "app.env",
            "secrets.json",
            "gemini_api_key.txt",
            "SERENE_GEMINI_API_KEY.txt",
            "api_key.txt",
            "cert.key",
            "cert.pem",
            "temp.tmp",
            "project.user",
            "~$readme.txt",
            "renderer/Serene_BurstDebugInformation_DoNotShip/Data/Plugins/lib_burst_generated.txt",
            "renderer/Serene_BackUpThisFolder_ButDontShipItWithYourGame/il2cppOutput/foo.cpp",
            "PrivateAssets/secret.vrm",
            "IKUSIA/model.fbx",
            "logs/debug.txt",
        };
        foreach (string path in excludedFiles)
            script.AppendLine($"Assert-Case '{path}' $false $true");

        string[] excludedDirs =
        {
            "renderer/Serene_BurstDebugInformation_DoNotShip",
            "renderer/Serene_BackUpThisFolder_ButDontShipItWithYourGame",
            "renderer/Custom_DoNotShip",
            "PrivateAssets",
            "IKUSIA",
            ".git",
            "logs",
        };
        foreach (string path in excludedDirs)
            script.AppendLine($"Assert-Case '{path}' $true $true");

        string[] includedFiles =
        {
            "Serene.App.exe",
            "Serene.App.dll",
            "Serene.App.deps.json",
            "Serene.App.runtimeconfig.json",
            "agent/Serene.Agent.exe",
            "agent/Serene.Agent.dll",
            "agent/Serene.Agent.deps.json",
            "agent/Serene.Agent.runtimeconfig.json",
            "agent/Serene.Agent.Core.dll",
            "Serene.Agent.Core.dll",
            "Newtonsoft.Json.dll",
            "Strings/Chat.ja.json",
            "Strings/Settings.ja.json",
            "Assets/Personas/mogana/persona.json",
            "Assets/Personas/shino/persona.json",
            "renderer/Serene.exe",
            "renderer/UnityPlayer.dll",
            "renderer/Serene_Data/globalgamemanagers",
            "LICENSE",
            "NOTICE",
            "licenses/THIRD_PARTY.md",
            "licenses/Kenney-Furniture-Kit.txt",
            "licenses/Quaternius-UAL.txt",
        };
        foreach (string path in includedFiles)
            script.AppendLine($"Assert-Case '{path}' $false $false");

        string[] includedDirs =
        {
            "agent",
            "renderer",
            "renderer/Serene_Data",
            "Assets/Personas/mogana",
            "Strings",
            "licenses",
        };
        foreach (string path in includedDirs)
            script.AppendLine($"Assert-Case '{path}' $true $false");

        script.AppendLine("if ($failures.Count -gt 0) { Write-Error ($failures -join '; '); exit 1 }");

        Temporary(tempDir =>
        {
            string runnerScript = Path.Combine(tempDir, "run-filter-checks.ps1");
            File.WriteAllText(runnerScript, script.ToString(), new UTF8Encoding(false));

            var psi = new ProcessStartInfo
            {
                FileName = "powershell",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(runnerScript);

            using Process proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start powershell");
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            Check(proc.WaitForExit(15000), "PowerShell filter test timed out");
            Check(proc.ExitCode == 0, $"Publish-SereneFilter.ps1 check failed (exit={proc.ExitCode}): {stderr} {stdout}");
        });
    }
}
