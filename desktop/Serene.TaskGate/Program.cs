#nullable enable
using System.IO;
using System.Text;

namespace Serene.TaskGate;

// PreToolUse hook executable invoked by `agy acp` before every tool call (T1 §1).
// Always prints a single UTF-8 JSON line to stdout and fails closed (deny) on any error.
internal static class Program
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static int Main(string[] args)
    {
        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = Utf8NoBom;

        try
        {
            TaskGateConfig? config = null;
            if (args.Length >= 1 && !string.IsNullOrWhiteSpace(args[0]))
            {
                string workspaceRoot = Path.GetFullPath(args[0].Trim());
                string configPath = Path.Combine(workspaceRoot, ".agents", "serene-gate.json");
                if (File.Exists(configPath))
                {
                    string configJson = File.ReadAllText(configPath, Encoding.UTF8);
                    config = TaskGateEvaluator.TryParseConfig(configJson);
                }
            }

            string rawStdin = Console.In.ReadToEnd();
            TaskGateEvaluationResult result = TaskGateEvaluator.Evaluate(rawStdin, config);

            TryAppendLog(config?.LogPath, result);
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

    private static void TryAppendLog(string? logPath, TaskGateEvaluationResult result)
    {
        if (string.IsNullOrWhiteSpace(logPath))
            return;
        try
        {
            string fullLogPath = Path.GetFullPath(logPath);
            string? dir = Path.GetDirectoryName(fullLogPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.AppendAllText(fullLogPath, result.ToLogEntryJson() + "\n", Utf8NoBom);
        }
        catch
        {
            // Logging errors must never cause the gate to crash or bypass deny.
        }
    }
}
