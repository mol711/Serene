#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Serene.Desktop;

internal sealed record WallpaperResult(bool Success, string Message);

internal sealed class LivelyWallpaperService
{
    private readonly DesktopOptions options;
    private readonly SessionLog log;
    public LivelyWallpaperService(DesktopOptions options, SessionLog log) { this.options = options; this.log = log; }

    // Kept separate from execution so command construction can be verified without changing a wallpaper.
    internal ProcessStartInfo BuildStartInfo(bool apply)
    {
        if (string.IsNullOrWhiteSpace(options.LivelyExecutable) || !File.Exists(options.LivelyExecutable))
            throw new InvalidOperationException("Lively.exeの場所を確認してください");
        if (options.LivelyMonitor < 1) throw new InvalidOperationException("ディスプレイ番号は1以上にしてください");
        var start = new ProcessStartInfo { FileName = options.LivelyExecutable, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(apply ? "setwp" : "closewp");
        if (apply)
        {
            if (string.IsNullOrWhiteSpace(options.LivelyWallpaperFolder) ||
                !File.Exists(Path.Combine(options.LivelyWallpaperFolder, "LivelyInfo.json")))
                throw new InvalidOperationException("壁紙の登録フォルダーを確認してください");
            start.ArgumentList.Add("--file");
            start.ArgumentList.Add(options.LivelyWallpaperFolder);
        }
        start.ArgumentList.Add("--monitor");
        start.ArgumentList.Add(options.LivelyMonitor.ToString(CultureInfo.InvariantCulture));
        return start;
    }

    public async Task<WallpaperResult> ExecuteAsync(bool apply)
    {
        string operation = apply ? "setwp" : "closewp";
        try
        {
            var start = BuildStartInfo(apply);
            log.Append($"Lively {operation}: 開始");
            using var command = Process.Start(start);
            if (command is null) return new(false, "Livelyのコマンドを起動できませんでした");
            using var timeout = new CancellationTokenSource(options.WallpaperTimeout);
            await command.WaitForExitAsync(timeout.Token);
            log.Append($"Lively {operation}: 終了コード {command.ExitCode}");
            return new(command.ExitCode == 0, command.ExitCode == 0
                ? "デスクトップで結果を確認してください" : $"Livelyコマンドの終了コード: {command.ExitCode}");
        }
        catch (OperationCanceledException)
        {
            log.Append($"Lively {operation}: 待機タイムアウト");
            return new(false, "Livelyの処理状況を確認してください");
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException)
        {
            log.Append($"Lively {operation}: {ex.Message}");
            return new(false, ex.Message);
        }
    }
}
