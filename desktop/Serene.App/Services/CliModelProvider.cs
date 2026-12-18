#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Which coding-assistant CLI a CliModelProvider drives.
internal enum CliAgentKind
{
    Claude,
    Codex,
    Antigravity
}

// The outcome of one CLI run: exit code, stdout, stderr, and an optional file the CLI wrote its last message to.
internal sealed record CliRunResult(int ExitCode, string StandardOutput, string StandardError, string? LastMessage);

// One CLI invocation: executable, arguments, stdin text, working directory and environment variables to remove.
internal sealed record CliRunRequest(
    string FileName,
    IReadOnlyList<string> Arguments,
    string StandardInput,
    string WorkingDirectory,
    IReadOnlyList<string> RemovedEnvironmentVariables,
    string? LastMessagePath);

// Starts a process and returns its output. Swapped for a fake in RegressionTests.
internal interface ICliProcessRunner
{
    Task<CliRunResult> RunAsync(CliRunRequest request, CancellationToken cancellationToken);
}

internal sealed class CliExecutableNotFoundException : Exception
{
    public CliExecutableNotFoundException(string fileName)
        : base($"'{fileName}' was not found.")
    {
    }
}

// Runs the CLI with no window and UTF-8 pipes; kills the whole process tree on cancel or timeout.
internal sealed class CliProcessRunner : ICliProcessRunner
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public async Task<CliRunResult> RunAsync(CliRunRequest request, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = request.FileName,
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in request.Arguments)
            startInfo.ArgumentList.Add(argument);
        foreach (string name in request.RemovedEnvironmentVariables)
            startInfo.Environment.Remove(name);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            throw new CliExecutableNotFoundException(request.FileName);
        }

        using CancellationTokenRegistration registration = cancellationToken.Register(() =>
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                // Already exited.
            }
        });

        Task<string> stdoutTask = ReadBoundedAsync(process.StandardOutput, MaxProcessOutputChars);
        Task<string> stderrTask = ReadBoundedAsync(process.StandardError, MaxProcessOutputChars);
        try
        {
            await process.StandardInput.WriteAsync(request.StandardInput).ConfigureAwait(false);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The CLI exited before reading stdin; its stderr says why.
        }

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        string? lastMessage = null;
        if (request.LastMessagePath is not null && File.Exists(request.LastMessagePath))
            lastMessage = await File.ReadAllTextAsync(request.LastMessagePath, Encoding.UTF8, CancellationToken.None).ConfigureAwait(false);

        return new CliRunResult(process.ExitCode, stdout, stderr, lastMessage);
    }

    private const int MaxProcessOutputChars = 4 * 1024 * 1024;

    private static async Task<string> ReadBoundedAsync(StreamReader reader, int maxChars)
    {
        var sb = new StringBuilder();
        var buffer = new char[8192];
        while (true)
        {
            int read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
            if (read == 0) break;
            int remaining = maxChars - sb.Length;
            if (remaining > 0)
                sb.Append(buffer, 0, Math.Min(read, remaining));
        }
        return sb.ToString();
    }
}

// Model Provider that answers model.generate through a locally installed, logged-in coding CLI
// (Claude Code `claude -p`, Codex `codex exec` or Antigravity `agy -p`) instead of an HTTP API with an API key.
// - The CLI uses its own sign-in (Claude / ChatGPT / Google account). API key variables are removed from
//   the child environment so a stray key is never used instead of the sign-in.
// - The CLI runs in an empty work folder with no tools (Claude), a read-only sandbox (Codex) or plan mode (Antigravity,
//   whose headless mode also denies shell commands). Antigravity saves every conversation, so Serene deletes the one it made.
// - Failures are classified into message-contract §5.6 codes; "not signed in" becomes auth_failed / not_logged_in.
internal sealed class CliModelProvider : IModelProvider
{
    public const string ProviderCodeNotFound = "cli_not_found";
    public const string ProviderCodeNotLoggedIn = "not_logged_in";
    public const string ProviderCodeInvalidModel = "invalid_model";

    private static readonly string[] ClaudeKeyVariables = { "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN" };
    private static readonly string[] CodexKeyVariables = { "OPENAI_API_KEY", "CODEX_API_KEY" };
    internal static readonly string[] AntigravityKeyVariables = { "GEMINI_API_KEY", "GOOGLE_API_KEY" };
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(15);
    private static readonly Regex ModelNamePattern = new("^[A-Za-z0-9][A-Za-z0-9._:\\-\\[\\]/]{0,99}$", RegexOptions.CultureInvariant);

    private readonly CliAgentKind kind;
    private readonly Func<string?> modelProvider;
    private readonly Func<int> defaultTimeoutMsProvider;
    private readonly ICliProcessRunner runner;
    private readonly Func<string?> executableResolver;
    private readonly string workRoot;
    private readonly Action<string> log;

    public CliModelProvider(
        CliAgentKind kind,
        Func<string?>? modelProvider = null,
        Func<int>? defaultTimeoutMsProvider = null,
        ICliProcessRunner? runner = null,
        Func<string?>? executableResolver = null,
        string? workRoot = null,
        Action<string>? log = null)
    {
        this.kind = kind;
        this.modelProvider = modelProvider ?? (() => null);
        this.defaultTimeoutMsProvider = defaultTimeoutMsProvider ?? (() => ModelGeneratePayload.DefaultTimeoutMs);
        this.runner = runner ?? new CliProcessRunner();
        this.executableResolver = executableResolver ?? (() => ResolveExecutable(kind));
        this.workRoot = workRoot ?? Path.Combine(Path.GetTempPath(), "Serene", "cli-ai");
        this.log = log ?? (_ => { });
    }

    public static string ExecutableName(CliAgentKind kind) => kind switch
    {
        CliAgentKind.Claude => "claude",
        CliAgentKind.Antigravity => "agy",
        _ => "codex"
    };

    public static string LoginCommand(CliAgentKind kind) => kind switch
    {
        CliAgentKind.Claude => "claude auth login",
        CliAgentKind.Antigravity => "agy login",
        _ => "codex login"
    };

    // Looks for the CLI on PATH, then in the folders its official installers use.
    public static string? ResolveExecutable(CliAgentKind kind)
    {
        string name = ExecutableName(kind);
        var candidates = new List<string>();
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(path))
        {
            foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                candidates.Add(Path.Combine(dir.Trim().Trim('"'), name + ".exe"));
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (kind == CliAgentKind.Claude)
        {
            candidates.Add(Path.Combine(home, ".local", "bin", "claude.exe"));
        }
        else if (kind == CliAgentKind.Antigravity)
        {
            candidates.Add(Path.Combine(localAppData, "agy", "bin", "agy.exe"));
        }
        else
        {
            candidates.Add(Path.Combine(localAppData, "Programs", "OpenAI", "Codex", "bin", "codex.exe"));
        }

        foreach (string candidate in candidates)
        {
            try
            {
                if (File.Exists(candidate)) return candidate;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                // Malformed PATH entry.
            }
        }
        return null;
    }

    public async Task<ModelGenerateResultPayload> GenerateAsync(
        ModelGeneratePayload request,
        CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));

        (string? systemText, string? conversation) = BuildPrompt(request.Messages);
        if (conversation is null)
        {
            return ErrorResult(ModelErrorCodes.ProviderError, "invalid_request", "model.generate requires at least one non-system message.");
        }

        string? model = NormalizeModel(modelProvider());
        if (model is not null && !ModelNamePattern.IsMatch(model))
        {
            return ErrorResult(ModelErrorCodes.ProviderError, ProviderCodeInvalidModel, "The model name contains characters that are not allowed.");
        }

        string? executable = executableResolver();
        if (executable is null)
        {
            log($"CLI generate skipped: {ExecutableName(kind)} not found.");
            return ErrorResult(ModelErrorCodes.ProviderError, ProviderCodeNotFound, $"{ExecutableName(kind)} CLI was not found.");
        }

        int timeoutMs = request.TimeoutMs is > 0 ? request.TimeoutMs.Value : ResolveDefaultTimeoutMs();
        string workDir = Path.Combine(workRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);
        try
        {
            CliRunRequest runRequest = kind switch
            {
                CliAgentKind.Claude => BuildClaudeRequest(executable, workDir, systemText, conversation, model),
                CliAgentKind.Antigravity => BuildAntigravityRequest(executable, workDir, systemText, conversation, model, timeoutMs),
                _ => BuildCodexRequest(executable, workDir, systemText, conversation, model)
            };

            log($"CLI request start: cli={ExecutableName(kind)} model={model ?? "(default)"} timeoutMs={timeoutMs}");
            CliRunResult result = await runner.RunAsync(runRequest, timeoutCts.Token).ConfigureAwait(false);
            ModelGenerateResultPayload payload = kind switch
            {
                CliAgentKind.Claude => ParseClaudeResult(result),
                CliAgentKind.Antigravity => ParseAntigravityResult(result),
                _ => ParseCodexResult(result)
            };
            if (kind == CliAgentKind.Antigravity)
                await DeleteAntigravityConversationAsync(executable, workDir, FindAntigravityConversationId(result.StandardOutput)).ConfigureAwait(false);
            if (payload.Error is not null)
                log($"CLI request error: cli={ExecutableName(kind)} code={payload.Error.Code} providerCode={payload.Error.ProviderCode} exit={result.ExitCode}");
            return payload;
        }
        catch (CliExecutableNotFoundException)
        {
            log($"CLI generate failed: {ExecutableName(kind)} could not be started.");
            return ErrorResult(ModelErrorCodes.ProviderError, ProviderCodeNotFound, $"{ExecutableName(kind)} CLI could not be started.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log($"CLI request cancelled: cli={ExecutableName(kind)}");
            return ErrorResult(ModelErrorCodes.Cancelled, "cancelled", "Generation was cancelled.");
        }
        catch (OperationCanceledException)
        {
            log($"CLI request timed out: cli={ExecutableName(kind)} timeoutMs={timeoutMs}");
            return ErrorResult(ModelErrorCodes.Timeout, "timeout", $"The CLI did not answer within {timeoutMs} ms.");
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
    }

    // Splits contract messages into the leading system text and a plain-text conversation.
    // A single user turn is passed as is; longer histories are written as a labelled transcript.
    public static (string? SystemText, string? Conversation) BuildPrompt(IReadOnlyList<ModelMessage>? messages)
    {
        if (messages is null || messages.Count == 0) return (null, null);

        var systemParts = new List<string>();
        var turns = new List<(string Role, string Text)>();
        foreach (ModelMessage message in messages)
        {
            if (message is null || string.IsNullOrEmpty(message.Text)) continue;
            string role = (message.Role ?? string.Empty).Trim().ToLowerInvariant();
            if (role == ModelRoles.System && turns.Count == 0)
                systemParts.Add(message.Text);
            else
                turns.Add((role, message.Text));
        }

        if (turns.Count == 0) return (null, null);
        string? systemText = systemParts.Count == 0 ? null : string.Join("\n\n", systemParts);

        if (turns.Count == 1 && turns[0].Role != ModelRoles.System && turns[0].Role != ModelRoles.Assistant)
            return (systemText, turns[0].Text);

        var sb = new StringBuilder();
        sb.Append("以下はこれまでの会話です。最後の［ユーザー］の発言に、指示どおりの JSON で答えてください。\n");
        foreach ((string role, string text) in turns)
        {
            string label = role switch
            {
                ModelRoles.Assistant => "［あなた］",
                ModelRoles.System => "［システム］",
                _ => "［ユーザー］"
            };
            sb.Append('\n').Append(label).Append('\n').Append(text).Append('\n');
        }
        return (systemText, sb.ToString().TrimEnd());
    }

    private static CliRunRequest BuildClaudeRequest(string executable, string workDir, string? systemText, string conversation, string? model)
    {
        var args = new List<string>
        {
            "-p",
            "--output-format", "json",
            "--no-session-persistence",
            "--tools", "",
            "--strict-mcp-config",
            "--setting-sources", ""
        };
        if (systemText is not null)
        {
            string systemFile = Path.Combine(workDir, "system-prompt.txt");
            File.WriteAllText(systemFile, systemText, new UTF8Encoding(false));
            args.Add("--system-prompt-file");
            args.Add(systemFile);
        }
        if (model is not null)
        {
            args.Add("--model");
            args.Add(model);
        }
        return new CliRunRequest(executable, args, conversation, workDir, ClaudeKeyVariables, LastMessagePath: null);
    }

    private static CliRunRequest BuildCodexRequest(string executable, string workDir, string? systemText, string conversation, string? model)
    {
        string lastMessagePath = Path.Combine(workDir, "last-message.txt");
        var args = new List<string>
        {
            "exec",
            "--ephemeral",
            "--skip-git-repo-check",
            "--ignore-user-config",
            "--sandbox", "read-only",
            "--color", "never",
            "-c", "model_reasoning_effort=\"low\"",
            "-o", lastMessagePath
        };
        if (model is not null)
        {
            args.Add("-m");
            args.Add(model);
        }
        args.Add("-");

        // Codex exec has no system-prompt option, so the instructions go first in the prompt.
        string prompt = systemText is null
            ? conversation
            : "# 指示\n" + systemText + "\n\n# 入力\n" + conversation;
        return new CliRunRequest(executable, args, prompt, workDir, CodexKeyVariables, lastMessagePath);
    }

    private static CliRunRequest BuildAntigravityRequest(string executable, string workDir, string? systemText, string conversation, string? model, int timeoutMs)
    {
        int timeoutSeconds = Math.Max(1, (int)Math.Ceiling(timeoutMs / 1000.0));
        var args = new List<string>
        {
            "--input-format", "stream-json",
            "--output-format", "stream-json",
            "--print-timeout", timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "s",
            "--disable-slash-commands",
            "--mode", "plan",
            "--effort", "low"
        };
        if (model is not null)
        {
            args.Add("--model");
            args.Add(model);
        }
        // The prompt comes from stdin (stream-json); "-p=" turns on print mode with no inline prompt.
        args.Add("-p=");

        // agy has no system-prompt option, so the instructions go first in the prompt (as for Codex).
        string prompt = systemText is null
            ? conversation
            : "# 指示\n" + systemText + "\n\n# 入力\n" + conversation;
        var line = new JObject
        {
            ["event"] = "user",
            ["message"] = new JObject { ["content"] = prompt }
        };
        return new CliRunRequest(executable, args, line.ToString(Formatting.None) + "\n", workDir, AntigravityKeyVariables, LastMessagePath: null);
    }

    // Parses `agy --output-format stream-json`: the last {"event":"result","result":{"status","response","error","finished_reason"}} line.
    public static ModelGenerateResultPayload ParseAntigravityResult(CliRunResult run)
    {
        JObject? result = FindStreamEvent(run.StandardOutput, "result")?["result"] as JObject;
        if (result is null)
        {
            ModelError fallback = ClassifyText(run.StandardError + "\n" + run.StandardOutput, run.ExitCode);
            return new ModelGenerateResultPayload { Error = fallback };
        }

        string status = ((string?)result["status"] ?? string.Empty).Trim().ToUpperInvariant();
        string response = ((string?)result["response"] ?? string.Empty).Trim();
        string finishedReason = ((string?)result["finished_reason"] ?? string.Empty).Trim().ToLowerInvariant();
        if (status == "SUCCESS" && finishedReason.Length == 0)
        {
            return response.Length == 0
                ? ErrorResult(ModelErrorCodes.ProviderError, "empty_output", "Antigravity returned no text.")
                : new ModelGenerateResultPayload { Text = response };
        }

        if (finishedReason == "print_timeout")
            return ErrorResult(ModelErrorCodes.Timeout, "print_timeout", "Antigravity stopped at its print timeout.");

        string error = ((string?)result["error"] ?? string.Empty).Trim();
        ModelError classified = ClassifyText(error + "\n" + run.StandardError, run.ExitCode);
        return new ModelGenerateResultPayload { Error = classified };
    }

    public static string? FindAntigravityConversationId(string? stdout)
    {
        JObject? init = FindStreamEvent(stdout, "init");
        JObject? result = FindStreamEvent(stdout, "result")?["result"] as JObject;
        string? id = (string?)init?["conversation_id"] ?? (string?)result?["conversation_id"];
        return id is not null && Guid.TryParse(id, out _) ? id : null;
    }

    // Deletes the conversation this call saved (only that ID; never other conversations). Failures are only logged.
    private Task DeleteAntigravityConversationAsync(string executable, string workDir, string? conversationId) =>
        DeleteAntigravityConversationAsync(runner, executable, workDir, conversationId, log);

    internal static async Task DeleteAntigravityConversationAsync(
        ICliProcessRunner processRunner,
        string executable,
        string workDir,
        string? conversationId,
        Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(conversationId) || !Guid.TryParse(conversationId.Trim(), out _)) return;
        string trimmedId = conversationId.Trim();
        using var cts = new CancellationTokenSource(CleanupTimeout);
        try
        {
            var cleanup = new CliRunRequest(
                executable,
                new[] { "conversations", "clean", "--yes", trimmedId },
                string.Empty,
                workDir,
                AntigravityKeyVariables,
                LastMessagePath: null);
            CliRunResult result = await processRunner.RunAsync(cleanup, cts.Token).ConfigureAwait(false);
            if (result.ExitCode != 0)
                log?.Invoke($"Antigravity conversation cleanup exited with {result.ExitCode}.");
        }
        catch (Exception ex) when (ex is OperationCanceledException or CliExecutableNotFoundException or IOException)
        {
            log?.Invoke($"Antigravity conversation cleanup failed ({ex.GetType().Name}).");
        }
    }

    private static JObject? FindStreamEvent(string? stdout, string eventName)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return null;
        string[] lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            if (!lines[i].StartsWith('{')) continue;
            try
            {
                JObject obj = JObject.Parse(lines[i]);
                if (string.Equals((string?)obj["event"], eventName, StringComparison.Ordinal))
                    return obj;
            }
            catch (JsonException)
            {
                // Not a JSON line.
            }
        }
        return null;
    }

    // Parses `claude -p --output-format json`: {"type":"result","is_error":bool,"result":string,"api_error":...}.
    public static ModelGenerateResultPayload ParseClaudeResult(CliRunResult run)
    {
        JObject? root = TryParseLastJsonObject(run.StandardOutput);
        if (root is null)
        {
            ModelError fallback = ClassifyText(run.StandardError + "\n" + run.StandardOutput, run.ExitCode);
            return new ModelGenerateResultPayload { Error = fallback };
        }

        string resultText = ((string?)root["result"] ?? string.Empty).Trim();
        bool isError = root["is_error"]?.Type == JTokenType.Boolean && (bool)root["is_error"]!;
        if (!isError && run.ExitCode == 0)
        {
            return string.IsNullOrWhiteSpace(resultText)
                ? ErrorResult(ModelErrorCodes.ProviderError, "empty_output", "Claude returned no text.")
                : new ModelGenerateResultPayload { Text = resultText };
        }

        string apiError = ((string?)root["api_error"] ?? string.Empty).Trim().ToLowerInvariant();
        int? status = root["api_error_status"]?.Type == JTokenType.Integer ? (int)root["api_error_status"]! : null;
        if (apiError is "no_credential" or "authentication_failed" || status is 401 or 403)
            return ErrorResult(ModelErrorCodes.AuthFailed, ProviderCodeNotLoggedIn, Shorten(resultText));
        if (status == 429)
            return ErrorResult(ModelErrorCodes.RateLimited, "429", Shorten(resultText));
        if (status == 404)
            return ErrorResult(ModelErrorCodes.ProviderError, "model_not_found", Shorten(resultText));

        ModelError classified = ClassifyText(resultText + "\n" + run.StandardError, run.ExitCode);
        return new ModelGenerateResultPayload { Error = classified };
    }

    // Codex writes its final message to the -o file; errors go to stderr with a non-zero exit code.
    public static ModelGenerateResultPayload ParseCodexResult(CliRunResult run)
    {
        string lastMessage = (run.LastMessage ?? string.Empty).Trim();
        if (run.ExitCode == 0 && lastMessage.Length > 0)
            return new ModelGenerateResultPayload { Text = lastMessage };

        if (run.ExitCode == 0)
            return ErrorResult(ModelErrorCodes.ProviderError, "empty_output", "Codex returned no final message.");

        ModelError classified = ClassifyText(run.StandardError + "\n" + run.StandardOutput, run.ExitCode);
        return new ModelGenerateResultPayload { Error = classified };
    }

    // Classifies CLI error text by the phrases both CLIs print for sign-in, limits and unknown models.
    public static ModelError ClassifyText(string? text, int exitCode)
    {
        string raw = text ?? string.Empty;
        string lower = raw.ToLowerInvariant();
        string message = Shorten(LastNonEmptyLine(raw) ?? $"The CLI exited with code {exitCode}.");

        if (lower.Contains("not logged in") || lower.Contains("please run /login") || lower.Contains("codex login") ||
            lower.Contains("agy login") || lower.Contains("sign in") || lower.Contains("unauthenticated") ||
            lower.Contains("401 unauthorized") || lower.Contains("unauthorized") || lower.Contains("not signed in"))
            return new ModelError { Code = ModelErrorCodes.AuthFailed, ProviderCode = ProviderCodeNotLoggedIn, Message = message };
        if (lower.Contains("usage limit") || lower.Contains("quota") || lower.Contains("resource_exhausted"))
            return new ModelError { Code = ModelErrorCodes.QuotaExceeded, ProviderCode = "usage_limit", Message = message };
        if (lower.Contains("rate limit") || lower.Contains("429"))
            return new ModelError { Code = ModelErrorCodes.RateLimited, ProviderCode = "429", Message = message };
        if (lower.Contains("model") && (lower.Contains("not found") || lower.Contains("not supported") || lower.Contains("does not exist")))
            return new ModelError { Code = ModelErrorCodes.ProviderError, ProviderCode = "model_not_found", Message = message };
        if (lower.Contains("error sending request") || lower.Contains("connection") && lower.Contains("failed") || lower.Contains("network"))
            return new ModelError { Code = ModelErrorCodes.Network, ProviderCode = "network", Message = message };

        return new ModelError { Code = ModelErrorCodes.ProviderError, ProviderCode = $"exit_{exitCode}", Message = message };
    }

    private static JObject? TryParseLastJsonObject(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return null;
        string[] lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            if (!lines[i].StartsWith('{')) continue;
            try
            {
                return JObject.Parse(lines[i]);
            }
            catch (JsonException)
            {
                // Not a JSON line.
            }
        }
        try
        {
            return JObject.Parse(stdout.Trim());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? LastNonEmptyLine(string text)
    {
        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? null : lines[^1];
    }

    private static string Shorten(string text) => text.Length <= 300 ? text : text[..300];

    private static string? NormalizeModel(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private int ResolveDefaultTimeoutMs()
    {
        int value = defaultTimeoutMsProvider();
        return value > 0 ? value : ModelGeneratePayload.DefaultTimeoutMs;
    }

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"CLI work folder could not be removed ({ex.GetType().Name}).");
        }
    }

    private static ModelGenerateResultPayload ErrorResult(string code, string providerCode, string message) => new()
    {
        Error = new ModelError { Code = code, ProviderCode = providerCode, Message = message }
    };

    public void Dispose()
    {
    }
}
