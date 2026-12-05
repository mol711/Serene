#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Serene.Shared;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// View orchestration only: process, pipe, storage and Lively IO live in services.
public partial class MainWindow : Window
{
    private readonly DesktopOptions options = DesktopOptions.FromEnvironment();
    private readonly RendererProcessService renderer = new();
    private readonly RuntimeLinkServer runtimeLink;
    private readonly LivelyWallpaperService wallpaper;
    private readonly SettingsStore settings;
    private readonly SessionLog sessionLog;
    private readonly PersonaStore personaStore;
    private string activePersonaId;
    private readonly AgentCoordinator agentCoordinator;
    private readonly AgentRuntime agentRuntime;
    private readonly SemaphoreSlim wallpaperCommandGate = new(1);
    private readonly CancellationTokenSource lifetime = new();
    private string? resumeRendererPath;
    private bool sessionLocked;
    private bool wallpaperRequested;
    private bool wallpaperApplied;

    public MainWindow()
    {
        settings = new SettingsStore(options.SettingsDirectory);
        sessionLog = new SessionLog(options.SettingsDirectory);
        runtimeLink = new RuntimeLinkServer(options.PipeName, message => sessionLog.Append("PipeB " + message));
        wallpaper = new LivelyWallpaperService(options, sessionLog);
        personaStore = new PersonaStore(options.SettingsDirectory);
        PersonaResolver personaResolver = settings.LoadPersonaResolver(message => sessionLog.Append("Settings " + message));
        activePersonaId = personaResolver.FallbackPersonaId;
        agentCoordinator = new AgentCoordinator(
            new RuntimeLinkCommandBridge(runtimeLink),
            new PermissionManager(isFurnitureEditing: () => runtimeLink.State?.Room?.EditingFurniture == true),
            personaStore,
            defaultPersonaId: activePersonaId,
            log: message => sessionLog.Append("PipeA " + message),
            personaResolver: personaResolver);
        agentRuntime = new AgentRuntime(
            agentCoordinator,
            options.AgentInProcess,
            options.AgentExecutable,
            log: message => sessionLog.Append("AgentRuntime " + message));
        InitializeComponent();
        Title = options.DisplayName;
        Loaded += OnLoaded;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        string? imagePath = settings.LoadImagePath();
        if (string.IsNullOrWhiteSpace(imagePath)) return;
        try { WallpaperImage.Source = LoadImage(imagePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or NotSupportedException or ArgumentException)
        {
            // Keep the bundled default image if the previously selected file is unavailable.
        }
    }

    private void ChooseImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "表示する画像を選ぶ", Filter = "画像ファイル (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg" };
        if (dialog.ShowDialog(this) != true) return;
        try { WallpaperImage.Source = LoadImage(dialog.FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or NotSupportedException or ArgumentException)
        {
            MessageBox.Show(this, "画像を読み込めませんでした。", options.DisplayName);
            return;
        }
        try { settings.SaveImagePath(dialog.FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "画像は表示できましたが、設定を保存できませんでした。", options.DisplayName);
        }
    }

    private static BitmapImage LoadImage(string path)
    {
        using var stream = File.OpenRead(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        return image;
    }

    // Pipe B listens from startup (message-contract 3.1). A second copy of the app cannot listen and exits.
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        runtimeLink.ConnectionChanged += connected => Dispatcher.InvokeAsync(() => ShowRuntimeLink(connected));
        try { runtimeLink.Start(); }
        catch (RuntimeLinkUnavailableException ex)
        {
            sessionLog.Append(ex.Message);
            MessageBox.Show(this, "すでに起動しています。先に起動したアプリを使ってください。", options.DisplayName);
            Close();
            return;
        }
        ShowRuntimeLink(false);
        StartAgentIntegration();
    }

    private void ShowRuntimeLink(bool connected) =>
        ExpressionStatus.Text = connected ? "Unityと接続中" : "Unityの接続を待っています";

    private async void Smile_Click(object sender, RoutedEventArgs e) => await SendExpressionAsync(Expressions.Happy);
    private async void ResetSmile_Click(object sender, RoutedEventArgs e) => await SendExpressionAsync(Expressions.Neutral);

    // A button press is the user's own request, so the expression is kept (no durationMs) until changed.
    private async Task SendExpressionAsync(string expression)
    {
        SmileButton.IsEnabled = false;
        ResetSmileButton.IsEnabled = false;
        ExpressionStatus.Text = "Unityに送信中…";
        try
        {
            CommandResultPayload result = await runtimeLink.SendCommandAsync(CommandVerbs.ExpressionSet,
                new CharacterCommandArgs { Expression = expression }, cancellationToken: lifetime.Token);
            ExpressionStatus.Text = result.Status switch
            {
                ResultStatus.Accepted or ResultStatus.Completed => expression == Expressions.Happy ? "笑顔にしました" : "笑顔を解除しました",
                ResultStatus.Failed when result.Reason == ResultReasons.UnityUnavailable => "Unityが接続していません。3Dを起動してください",
                _ => $"Unityが実行しませんでした（{result.Status} / {result.Reason}）"
            };
        }
        catch (TimeoutException) { ExpressionStatus.Text = "Unityからの応答がタイムアウトしました"; }
        catch (OperationCanceledException) { }
        finally
        {
            SmileButton.IsEnabled = true;
            ResetSmileButton.IsEnabled = true;
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)) return;
        sessionLog.Append(e.Reason.ToString());
        _ = Dispatcher.InvokeAsync(() => ApplySessionChange(e.Reason));
    }

    private void ApplySessionChange(SessionSwitchReason reason)
    {
        if (!IsLoaded) return;
        sessionLocked = reason == SessionSwitchReason.SessionLock;
        _ = UpdateWallpaperAsync(locked: sessionLocked);
        if (sessionLocked)
        {
            StartRendererButton.IsEnabled = false;
            if (renderer.ExecutablePath is string path && RequestRendererStop()) resumeRendererPath = path;
        }
        else
        {
            UpdateRendererStartButton();
            TryResumeRenderer();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        resumeRendererPath = null;
        lifetime.Cancel();
        lifetime.Dispose();
        agentRuntime.Shutdown(TimeSpan.FromSeconds(2));
        _ = runtimeLink.DisposeAsync().AsTask();
        base.OnClosed(e);
    }
}
