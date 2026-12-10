#nullable enable
using System.Diagnostics;
using System.IO;

namespace Serene.Desktop;

// How the renderer process ended. StopRequested is true when Serene asked it to close (user stop, PC lock, app exit).
internal readonly record struct RendererExit(int ExitCode, bool StopRequested);

internal sealed class RendererProcessService
{
    private Process? process;
    public bool IsRunning => process is not null;
    public string? ExecutablePath { get; private set; }
    public bool StopRequested { get; private set; }

    public async Task<RendererExit> RunAsync(string executablePath, Action onStarted)
    {
        if (IsRunning) throw new InvalidOperationException("描画プロセスは実行中です。");
        var started = Process.Start(new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executablePath))!,
            UseShellExecute = false
        }) ?? throw new InvalidOperationException("描画プロセスを開始できませんでした。");
        process = started;
        ExecutablePath = executablePath;
        try
        {
            onStarted();
            await started.WaitForExitAsync();
            return new RendererExit(started.ExitCode, StopRequested);
        }
        finally
        {
            started.Dispose();
            process = null;
            ExecutablePath = null;
            StopRequested = false;
        }
    }

    public bool RequestStop()
    {
        if (process is null || StopRequested || process.HasExited) return false;
        StopRequested = process.CloseMainWindow();
        return StopRequested;
    }
}
