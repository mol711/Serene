#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;

namespace Serene.Desktop;

public partial class MainWindow
{
    private void StartRenderer_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartRenderer) return;
        string? resolved = RendererExecutableResolver.TryResolve(options.RendererExecutable);
        if (resolved is not null)
        {
            _ = RunRendererAsync(resolved);
            return;
        }
        var dialog = new OpenFileDialog
        {
            Title = "Unityでビルドした描画アプリを選ぶ",
            Filter = "実行ファイル (*.exe)|*.exe",
            FileName = RendererExecutableResolver.ExecutableFileName
        };
        if (dialog.ShowDialog(this) == true) _ = RunRendererAsync(dialog.FileName);
    }

    private async Task RunRendererAsync(string executablePath)
    {
        if (!CanStartRenderer) return;
        try
        {
            int exitCode = await renderer.RunAsync(executablePath, () =>
            {
                StartRendererButton.IsEnabled = false;
                StopRendererButton.IsEnabled = true;
                RendererStatus.Text = "3Dプロセスが実行中";
            });
            RendererStatus.Text = exitCode == 0 ? "3Dは停止中" : $"3Dが終了しました（終了コード {exitCode}）";
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
        {
            RendererStatus.Text = "3Dを起動できませんでした";
            MessageBox.Show(this, $"3Dを起動できませんでした。\n{ex.Message}", options.DisplayName);
        }
        finally
        {
            UpdateRendererStartButton();
            StopRendererButton.IsEnabled = false;
            TryResumeRenderer();
        }
    }

    private void StopRenderer_Click(object sender, RoutedEventArgs e)
    {
        resumeRendererPath = null;
        RequestRendererStop();
    }

    private bool RequestRendererStop()
    {
        if (!renderer.IsRunning || renderer.StopRequested) return false;
        try
        {
            bool requested = renderer.RequestStop();
            RendererStatus.Text = requested ? "3Dの終了を待っています" : "Unityのウィンドウを確認してください";
            return requested;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            RendererStatus.Text = "3Dに終了を要求できませんでした";
            Debug.WriteLine(ex.Message);
            return false;
        }
    }

    private void TryResumeRenderer()
    {
        if (!CanStartRenderer || resumeRendererPath is not string path) return;
        resumeRendererPath = null;
        _ = RunRendererAsync(path);
    }

    private bool CanStartRenderer => !sessionLocked && !renderer.IsRunning && !wallpaperRequested && !wallpaperApplied;

    private void UpdateRendererStartButton() => StartRendererButton.IsEnabled = CanStartRenderer;

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!renderer.IsRunning) return;
        e.Cancel = true;
        MessageBox.Show(this, "アプリを閉じる前に、3Dを終了してください。", options.DisplayName);
    }
}
