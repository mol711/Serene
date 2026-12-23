#nullable enable
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Serene.Shared.Contract;

namespace Serene.Desktop.Settings;

// "起動と終了": start with Windows, close button behavior, starting 3D with Serene, how the 3D is shown, and how the
// pomodoro timer is shown in the wallpaper and the mascot (a window or a panel on the 3D).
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
            TextEditorTextBox.Text = state.TextEditor;
            TimerWallpaperOverlayRadio.IsChecked = state.TimerWallpaper == TimerDisplays.Overlay;
            TimerWallpaperWindowRadio.IsChecked = state.TimerWallpaper != TimerDisplays.Overlay;
            TimerMascotOverlayRadio.IsChecked = state.TimerMascot == TimerDisplays.Overlay;
            TimerMascotWindowRadio.IsChecked = state.TimerMascot != TimerDisplays.Overlay;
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
        TextEditorTitleText.Text = s.ResidentTextEditorTitle;
        TextEditorBrowseButton.Content = s.ResidentTextEditorBrowse;
        TextEditorResetButton.Content = s.ResidentTextEditorReset;
        TextEditorHintText.Text = s.ResidentTextEditorHint;
        ClockHintText.Text = s.ResidentClockHint;
        TimerDisplayTitleText.Text = s.ResidentTimerDisplayTitle;
        TimerWallpaperLabelText.Text = s.ResidentTimerWallpaperLabel;
        TimerMascotLabelText.Text = s.ResidentTimerMascotLabel;
        TimerWallpaperOverlayRadio.Content = s.ResidentTimerOverlay;
        TimerMascotOverlayRadio.Content = s.ResidentTimerOverlay;
        TimerWallpaperWindowRadio.Content = s.ResidentTimerWindow;
        TimerMascotWindowRadio.Content = s.ResidentTimerWindow;
        TimerDisplayHintText.Text = s.ResidentTimerDisplayHint;
        AutomationProperties.SetName(TextEditorTextBox, s.ResidentTextEditorTitle);
    }

    // Checked/Unchecked (not Click) so that mouse, keyboard and UI Automation toggles all save.
    private void StartWithWindows_Changed(object sender, RoutedEventArgs e)
    {
        if (refreshing) return;
        ShowResult(host.SetStartWithWindows(StartWithWindowsCheckBox.IsChecked == true));
    }

    private void ResidentOption_Changed(object sender, RoutedEventArgs e) => SaveFromControls();

    // The text editor is saved when the box loses focus or on Enter (not on every key).
    private void TextEditor_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => SaveTextEditorIfChanged();

    private void TextEditor_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        SaveTextEditorIfChanged();
    }

    private void TextEditorBrowse_Click(object sender, RoutedEventArgs e)
    {
        SettingsStrings s = host.SettingsStrings;
        var dialog = new OpenFileDialog { Title = s.ResidentTextEditorFileDialogTitle, Filter = s.ResidentTextEditorFileFilter };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        // Quoted, so a path with spaces stays one program when arguments are added by hand later.
        TextEditorTextBox.Text = "\"" + dialog.FileName + "\"";
        SaveFromControls();
    }

    private void TextEditorReset_Click(object sender, RoutedEventArgs e)
    {
        TextEditorTextBox.Text = TextEditorLauncher.Default;
        SaveFromControls();
    }

    private void SaveTextEditorIfChanged()
    {
        if (refreshing) return;
        if (TextEditorLauncher.Normalize(TextEditorTextBox.Text) == host.GetResidentState().TextEditor) return;
        SaveFromControls();
    }

    private void SaveFromControls()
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
                : PowerActions.Menu,
            TextEditor = TextEditorLauncher.Normalize(TextEditorTextBox.Text),
            TimerWallpaper = TimerWallpaperWindowRadio.IsChecked == true ? TimerDisplays.Window : TimerDisplays.Overlay,
            TimerMascot = TimerMascotWindowRadio.IsChecked == true ? TimerDisplays.Window : TimerDisplays.Overlay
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
