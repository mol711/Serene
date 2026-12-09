#nullable enable
using System.Windows;
using System.Windows.Controls;

namespace Serene.Desktop.Settings;

public partial class DeveloperSectionView : UserControl
{
    private readonly ISettingsHost host;

    internal DeveloperSectionView(ISettingsHost host)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        InitializeComponent();
        ApplyStrings();
        Refresh();
    }

    public void Refresh()
    {
        DeveloperViewState state = host.GetDeveloperState();
        RendererStatusText.Text = state.RendererStatus;
        StartRendererButton.IsEnabled = state.CanStartRenderer;
        StopRendererButton.IsEnabled = state.CanStopRenderer;

        ExpressionStatusText.Text = state.ExpressionStatus;
        SmileButton.IsEnabled = state.CanSendExpression;
        ResetSmileButton.IsEnabled = state.CanSendExpression;

        WallpaperStatusText.Text = state.WallpaperStatus;
        WallpaperStatusText.Visibility = string.IsNullOrWhiteSpace(state.WallpaperStatus)
            ? Visibility.Collapsed
            : Visibility.Visible;
        ApplyWallpaperButton.IsEnabled = state.CanChangeWallpaper;
        CloseWallpaperButton.IsEnabled = state.CanChangeWallpaper;

        if (!ReferenceEquals(WallpaperImage.Source, state.WallpaperPreview))
            WallpaperImage.Source = state.WallpaperPreview;

        AgentActionText.Text = state.AgentActionStatus;
        AgentActionText.Visibility = string.IsNullOrWhiteSpace(state.AgentActionStatus)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void ApplyStrings()
    {
        SettingsStrings s = host.SettingsStrings;
        SectionTitleText.Text = s.DevSectionTitle;
        RendererGroupTitleText.Text = s.DevRendererGroupTitle;
        ExpressionGroupTitleText.Text = s.DevExpressionGroupTitle;
        WallpaperGroupTitleText.Text = s.DevWallpaperGroupTitle;
        ImageGroupTitleText.Text = s.DevImageGroupTitle;
        FolderGroupTitleText.Text = s.DevFolderGroupTitle;

        StartRendererButton.Content = s.DevStartRendererButton;
        StopRendererButton.Content = s.DevStopRendererButton;
        SmileButton.Content = s.DevSmileButton;
        ResetSmileButton.Content = s.DevResetSmileButton;
        ApplyWallpaperButton.Content = s.DevApplyWallpaperButton;
        CloseWallpaperButton.Content = s.DevCloseWallpaperButton;
        ChooseImageButton.Content = s.DevChooseImageButton;
        OpenSettingsFolderButton.Content = s.DevOpenSettingsFolderButton;
    }

    private void StartRenderer_Click(object sender, RoutedEventArgs e)
    {
        Window? owner = Window.GetWindow(this);
        if (owner is not null)
            host.StartRenderer(owner);
    }

    private void StopRenderer_Click(object sender, RoutedEventArgs e) => host.StopRenderer();

    private async void Smile_Click(object sender, RoutedEventArgs e) => await host.SendSmileAsync();

    private async void ResetSmile_Click(object sender, RoutedEventArgs e) => await host.ResetSmileAsync();

    private async void ApplyWallpaper_Click(object sender, RoutedEventArgs e) => await host.ApplyWallpaperAsync();

    private async void CloseWallpaper_Click(object sender, RoutedEventArgs e) => await host.CloseWallpaperAsync();

    private void ChooseImage_Click(object sender, RoutedEventArgs e)
    {
        Window? owner = Window.GetWindow(this);
        if (owner is not null)
            host.ChooseImage(owner);
    }

    private void OpenSettingsFolder_Click(object sender, RoutedEventArgs e)
    {
        Window? owner = Window.GetWindow(this);
        if (owner is not null)
            host.OpenSettingsFolder(owner);
    }
}
