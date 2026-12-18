#nullable enable
using System.IO;
using System.Text;

namespace Serene.TaskGate;

// PreToolUse hook executable invoked by `agy acp` before every tool call (T1 §1).
// Always prints a single UTF-8 JSON line to stdout and fails closed (deny) on any error.
internal static class Program
{
    private const int MaxStdinChars = 1024 * 1024;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static int Main(string[] args)
    {
        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = Utf8NoBom;

        try
        {
            TaskGateConfig? config = null;
            string? expectedWorkspace = null;
            if (args.Length >= 1 && !string.IsNullOrWhiteSpace(args[0]))
            {
                expectedWorkspace = TaskGateEvaluator.NormalizeWorkspaceRoot(args[0]);
                string agentsDir = Path.Combine(expectedWorkspace, ".agents");
                string configPath = Path.Combine(agentsDir, "serene-gate.json");
                if (Directory.Exists(agentsDir) &&
                    File.Exists(configPath) &&
                    !IsReparsePoint(agentsDir) &&
                    !IsReparsePoint(configPath))
                {
                    string configJson = File.ReadAllText(configPath, Encoding.UTF8);
                    TaskGateConfig? parsed = TaskGateEvaluator.TryParseConfig(configJson);
                    if (parsed is not null)
                    {
                        StringComparison cmp = OperatingSystem.IsWindows()
                            ? StringComparison.OrdinalIgnoreCase
                            : StringComparison.Ordinal;
                        string configuredRoot = TaskGateEvaluator.NormalizeWorkspaceRoot(parsed.WorkspaceRoot);
                        if (!string.IsNullOrEmpty(expectedWorkspace) &&
                            string.Equals(configuredRoot, expectedWorkspace, cmp))
                        {
                            config = parsed;
                        }
                    }
                }
            }

            if (!TryReadBoundedStdin(Console.In, MaxStdinChars, out string rawStdin))
            {
                Console.Out.WriteLine(TaskGateDecision.Deny(TaskGateEvaluator.ReasonInvalidInput).ToJsonLine());
                Console.Out.Flush();
                return 0;
            }

            TaskGateEvaluationResult result = TaskGateEvaluator.Evaluate(rawStdin, config);

            TryAppendLog(config?.LogPath, expectedWorkspace, result);
            Console.Out.WriteLine(result.Decision.ToJsonLine());
            Console.Out.Flush();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Out.WriteLine(TaskGateDecision.Deny("Serene gate error: " + ex.GetType().Name).ToJsonLine());
            Console.Out.Flush();
            return 0;
        }
    }

    private static bool TryReadBoundedStdin(TextReader reader, int maxChars, out string text)
    {
        var sb = new StringBuilder();
        var buffer = new char[4096];
        int remaining = maxChars;
        while (true)
        {
            int toRead = Math.Min(buffer.Length, remaining + 1);
            int read = reader.Read(buffer, 0, toRead);
            if (read == 0)
            {
                text = sb.ToString();
                return true;
            }
            if (read > remaining)
            {
                text = string.Empty;
                return false;
            }
            sb.Append(buffer, 0, read);
            remaining -= read;
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    private static void TryAppendLog(string? logPath, string? workspaceRoot, TaskGateEvaluationResult result)
    {
        if (string.IsNullOrWhiteSpace(logPath))
            return;
        try
        {
            string trimmed = logPath.Trim();
            if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
                return;

            string fullLogPath = Path.GetFullPath(trimmed);
            if (!string.IsNullOrEmpty(workspaceRoot) && TaskGateEvaluator.IsInsideWorkspace(fullLogPath, workspaceRoot))
                return;

            if (File.Exists(fullLogPath) && IsReparsePoint(fullLogPath))
                return;

            string? dir = Path.GetDirectoryName(fullLogPath);
            if (!string.IsNullOrEmpty(dir))
            {
                if (Directory.Exists(dir) && IsReparsePoint(dir))
                    return;
                Directory.CreateDirectory(dir);
            }
            File.AppendAllText(fullLogPath, result.ToLogEntryJson() + "\n", Utf8NoBom);
        }
        catch
        {
            // Logging errors must never cause the gate to crash or bypass deny.
        }
    }
}
