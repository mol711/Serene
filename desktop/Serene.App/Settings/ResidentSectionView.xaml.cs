#nullable enable
using System.Windows;
using System.Windows.Controls;
using Serene.Shared.Contract;

namespace Serene.Desktop.Settings;

// "起動と終了": start with Windows, close button behavior, starting 3D with Serene, and how the 3D is shown.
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
            DisplayRoomRadio.IsChecked = state.DisplayMode == DisplayModes.Room;
            DisplayWallpaperRadio.IsChecked = state.DisplayMode == DisplayModes.Wallpaper;
            DisplayMascotRadio.IsChecked = state.DisplayMode == DisplayModes.Mascot;
            AutoMascotCheckBox.IsChecked = state.AutoMascot;
            PowerMenuRadio.IsChecked = state.PowerAction == PowerActions.Menu;
            PowerCloseRendererRadio.IsChecked = state.PowerAction == PowerActions.CloseRenderer;
            PowerQuitRadio.IsChecked = state.PowerAction == PowerActions.QuitSerene;
            PowerToggleRadio.IsChecked = state.PowerAction == PowerActions.ToggleDisplay;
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
        DisplayModeTitleText.Text = s.ResidentDisplayModeTitle;
        DisplayRoomRadio.Content = s.ResidentDisplayRoom;
        DisplayWallpaperRadio.Content = s.ResidentDisplayWallpaper;
        DisplayMascotRadio.Content = s.ResidentDisplayMascot;
        AutoMascotText.Text = s.ResidentAutoMascot;
        DisplayModeHintText.Text = s.ResidentDisplayModeHint;
        PowerTitleText.Text = s.ResidentPowerTitle;
        PowerMenuRadio.Content = s.ResidentPowerMenu;
        PowerCloseRendererRadio.Content = s.ResidentPowerCloseRenderer;
        PowerQuitRadio.Content = s.ResidentPowerQuit;
        PowerToggleRadio.Content = s.ResidentPowerToggle;
        PowerHintText.Text = s.ResidentPowerHint;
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
            DisplayMode = DisplayMascotRadio.IsChecked == true ? DisplayModes.Mascot
                : DisplayWallpaperRadio.IsChecked == true ? DisplayModes.Wallpaper
                : DisplayModes.Room,
            AutoMascot = AutoMascotCheckBox.IsChecked == true,
            PowerAction = PowerCloseRendererRadio.IsChecked == true ? PowerActions.CloseRenderer
                : PowerQuitRadio.IsChecked == true ? PowerActions.QuitSerene
                : PowerToggleRadio.IsChecked == true ? PowerActions.ToggleDisplay
                : PowerActions.Menu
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
