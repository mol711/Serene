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

        if (!ReferenceEquals(WallpaperImage.Source, state.WallpaperPreview))
            WallpaperImage.Source = state.WallpaperPreview;
        bool hasImage = state.WallpaperPreview is not null;
        WallpaperImage.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
        WallpaperNoneText.Visibility = hasImage ? Visibility.Collapsed : Visibility.Visible;
        WallpaperPathText.Text = state.WallpaperPreviewPath ?? string.Empty;
        WallpaperPathText.Visibility = string.IsNullOrEmpty(state.WallpaperPreviewPath) ? Visibility.Collapsed : Visibility.Visible;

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
        ImageGroupTitleText.Text = s.DevImageGroupTitle;
        FolderGroupTitleText.Text = s.DevFolderGroupTitle;

        StartRendererButton.Content = s.DevStartRendererButton;
        StopRendererButton.Content = s.DevStopRendererButton;
        WallpaperHintText.Text = s.DevImageHint;
        WallpaperNoneText.Text = s.DevImageNone;
        OpenSettingsFolderButton.Content = s.DevOpenSettingsFolderButton;
    }

    private void StartRenderer_Click(object sender, RoutedEventArgs e)
    {
        Window? owner = Window.GetWindow(this);
        if (owner is not null)
            host.StartRenderer(owner);
    }

    private void StopRenderer_Click(object sender, RoutedEventArgs e) => host.StopRenderer();

    private void OpenSettingsFolder_Click(object sender, RoutedEventArgs e)
    {
        Window? owner = Window.GetWindow(this);
        if (owner is not null)
            host.OpenSettingsFolder(owner);
    }
}
