#nullable enable
using System.Windows;
using System.Windows.Controls;

namespace Serene.Desktop.Settings;

// "起動と終了": start with Windows, close button behavior, and starting 3D with Serene.
// Each change is saved immediately.
public partial class ResidentSectionView : UserControl
{
    private readonly ISettingsHost host;
    private bool refreshing;

    internal ResidentSectionView(ISettingsHost host)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        InitializeComponent();
        ApplyStrings();
        Refresh();
    }

    public void Refresh()
    {
        ResidentViewState state = host.GetResidentState();
        // Setting IsChecked raises Checked/Unchecked; those are not user changes.
        refreshing = true;
        try
        {
            StartWithWindowsCheckBox.IsChecked = state.StartWithWindows;
            StartWithWindowsCheckBox.IsEnabled = state.StartWithWindowsAvailable;
            CloseToTrayCheckBox.IsChecked = state.CloseToTray;
            LaunchRendererCheckBox.IsChecked = state.LaunchRendererOnStart;
            MascotModeCheckBox.IsChecked = state.MascotMode;
        }
        finally
        {
            refreshing = false;
        }
    }

    private void ApplyStrings()
    {
        SettingsStrings s = host.SettingsStrings;
        SectionTitleText.Text = s.ResidentSectionTitle;
        StartWithWindowsCheckBox.Content = s.ResidentStartWithWindows;
        StartWithWindowsHintText.Text = s.ResidentStartWithWindowsHint;
        CloseToTrayCheckBox.Content = s.ResidentCloseToTray;
        CloseToTrayHintText.Text = s.ResidentCloseToTrayHint;
        LaunchRendererCheckBox.Content = s.ResidentLaunchRenderer;
        MascotModeCheckBox.Content = s.ResidentMascotMode;
        MascotModeHintText.Text = s.ResidentMascotModeHint;
    }

    // Checked/Unchecked (not Click) so that mouse, keyboard and UI Automation toggles all save.
    private void StartWithWindows_Changed(object sender, RoutedEventArgs e)
    {
        if (refreshing) return;
        ShowResult(host.SetStartWithWindows(StartWithWindowsCheckBox.IsChecked == true));
    }

    private void ResidentOption_Changed(object sender, RoutedEventArgs e)
    {
        if (refreshing) return;
        ShowResult(host.SaveResidentSettings(new ResidentSettings
        {
            CloseToTray = CloseToTrayCheckBox.IsChecked == true,
            LaunchRendererOnStart = LaunchRendererCheckBox.IsChecked == true,
            MascotMode = MascotModeCheckBox.IsChecked == true
        }));
    }

    private void ShowResult(ResidentSaveResult result)
    {
        ResultText.Text = result.Message;
        ResultText.Visibility = string.IsNullOrWhiteSpace(result.Message) ? Visibility.Collapsed : Visibility.Visible;
        // Reflect what was actually saved (a failed change goes back to the stored value).
        Refresh();
    }
}
