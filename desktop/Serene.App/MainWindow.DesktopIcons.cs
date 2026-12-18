#nullable enable
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Ticket F2-4: the power, settings and chat icons on the wallpaper (top left, bottom right of the wallpaper's monitor)
// and, in a column at the top left of the character box, on the mascot while the cursor is on the character
// (room.mascotHover, contract version 1.8). Dragging the character hides them at once (room.mascotDragging).
// The icons are drawn by Serene in small transparent windows, with the same shapes and colors as the chat window,
// so the persona's look (theme.json) applies to them too.
public partial class MainWindow
{
    private const int WallpaperIconMargin = 20;

    private DesktopIconWindow? cornerIcons;   // power, settings
    private DesktopIconWindow? chatIcons;     // chat
    private DesktopIconWindow? mascotIcons;   // power, settings, chat in a column (mascot)
    private Button? powerIconButton;
    private Button? mascotPowerButton;
    private Button? powerIconPressed;
    private ContextMenu? powerMenu;
    private DispatcherTimer? iconHideTimer;

    // From FollowShownDisplayMode (every room state of the mascot) and EndDisplay.
    private void UpdateDesktopIcons()
    {
        if (isClosed) return;
        RoomState? room = runtimeLink.IsConnected ? runtimeLink.State?.Room : null;
        // The pomodoro on the 3D follows the same room states (display mode, wallpaper monitor, mascot's monitor).
        NoteMascotBox(room);
        PresentPomodoro(TimerPresentReason.DisplayChanged);
        switch (DesktopIconPolicy.For(renderer.IsRunning, room))
        {
            case DesktopIconPlacement.Wallpaper:
                StopIconHideTimer();
                mascotIcons?.Hide();
                int left, top, right, bottom;
                if (room?.WallpaperMonitor is ScreenRect monitor)
                    DesktopIconWindow.WorkAreaOf(monitor.X, monitor.Y, monitor.Width, monitor.Height, out left, out top, out right, out bottom);
                else
                    DesktopIconWindow.PrimaryWorkArea(out left, out top, out right, out bottom);
                EnsureDesktopIcons();
                cornerIcons!.ShowAt(left + WallpaperIconMargin, top + WallpaperIconMargin, DesktopIconWindow.Anchor.TopLeft, topmost: false);
                chatIcons!.ShowAt(right - WallpaperIconMargin, bottom - WallpaperIconMargin, DesktopIconWindow.Anchor.BottomRight, topmost: false);
                break;
            case DesktopIconPlacement.Mascot:
                StopIconHideTimer();
                cornerIcons?.Hide();
                chatIcons?.Hide();
                EnsureDesktopIcons();
                if (mascotIcons!.IsVisible) break; // stays put: does not shake with the character's motion
                ScreenRect box = room!.MascotBox!;
                mascotIcons.ShowAt(box.X, box.Y, DesktopIconWindow.Anchor.TopLeft, topmost: true);
                break;
            case DesktopIconPlacement.HideNow:
                HideDesktopIcons();
                break;
            case DesktopIconPlacement.HideSoon:
                if (cornerIcons?.IsVisible != true && chatIcons?.IsVisible != true && mascotIcons?.IsVisible != true) break;
                iconHideTimer ??= CreateIconHideTimer();
                if (!iconHideTimer.IsEnabled) iconHideTimer.Start();
                break;
            default:
                HideDesktopIcons();
                break;
        }
    }

    private DispatcherTimer CreateIconHideTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = DesktopIconPolicy.HideDelay };
        timer.Tick += (_, _) =>
        {
            // The cursor is on an icon, or the power menu is open: keep them and look again.
            if (cornerIcons?.IsMouseOver == true || chatIcons?.IsMouseOver == true || mascotIcons?.IsMouseOver == true ||
                powerMenu?.IsOpen == true) return;
            HideDesktopIcons();
        };
        return timer;
    }

    private void StopIconHideTimer() => iconHideTimer?.Stop();

    private void HideDesktopIcons()
    {
        StopIconHideTimer();
        if (powerMenu is not null) powerMenu.IsOpen = false;
        cornerIcons?.Hide();
        chatIcons?.Hide();
        mascotIcons?.Hide();
    }

    private void CloseDesktopIcons()
    {
        HideDesktopIcons();
        cornerIcons?.Close();
        chatIcons?.Close();
        mascotIcons?.Close();
        cornerIcons = chatIcons = mascotIcons = null;
    }

    private void EnsureDesktopIcons()
    {
        if (cornerIcons is not null && chatIcons is not null && mascotIcons is not null) return;
        powerIconButton = DesktopIconButton(null, "IconPowerStroke", settingsStrings.DesktopIconPower, PowerIcon_Click);
        cornerIcons = new DesktopIconWindow("Serene icons", Orientation.Horizontal, powerIconButton, SettingsIconButton());
        chatIcons = new DesktopIconWindow("Serene chat icon", Orientation.Horizontal, ChatIconButton());
        mascotPowerButton = DesktopIconButton(null, "IconPowerStroke", settingsStrings.DesktopIconPower, PowerIcon_Click);
        mascotIcons = new DesktopIconWindow("Serene mascot icons", Orientation.Vertical, mascotPowerButton, SettingsIconButton(), ChatIconButton());
        foreach (DesktopIconWindow window in new[] { cornerIcons, chatIcons, mascotIcons })
            window.MouseLeave += (_, _) => UpdateDesktopIcons();
    }

    private Button SettingsIconButton() =>
        DesktopIconButton("IconGearFill", "IconGearStroke", settingsStrings.DesktopIconSettings, (_, _) => OpenSettingsWindow());

    private Button ChatIconButton() =>
        DesktopIconButton(null, "IconChatStroke", settingsStrings.DesktopIconChat, (_, _) => ShowChatWindow());

    private Button DesktopIconButton(string? fillKey, string strokeKey, string name, RoutedEventHandler click)
    {
        var button = new Button { Style = (Style)FindResource("SereneRoundIconButtonStyle"), ToolTip = name };
        if (fillKey is not null) button.SetResourceReference(TagProperty, fillKey);
        button.SetResourceReference(ContentProperty, strokeKey);
        AutomationProperties.SetName(button, name);
        button.Click += click;
        return button;
    }

    private void PowerIcon_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button pressed) powerIconPressed = pressed;
        sessionLog.Append($"Power icon: {residentSettings.PowerAction}");
        switch (residentSettings.PowerAction)
        {
            // "じゃあね" and a wave first (MainWindow.Companion.cs).
            case PowerActions.CloseRenderer:
                FarewellThen(() => ((ISettingsHost)this).StopRenderer());
                break;
            case PowerActions.QuitSerene:
                FarewellThen(RequestExit);
                break;
            case PowerActions.ToggleDisplay:
                ToggleDisplayFromIcon();
                break;
            default:
                ShowPowerMenu();
                break;
        }
    }

    private void ShowPowerMenu()
    {
        if (powerIconPressed is null) return;
        SettingsStrings s = settingsStrings;
        powerMenu ??= new ContextMenu();
        powerMenu.Items.Clear();
        powerMenu.Items.Add(PowerMenuItem(s.PowerMenuCloseRenderer, () => FarewellThen(() => ((ISettingsHost)this).StopRenderer())));
        powerMenu.Items.Add(PowerMenuItem(s.PowerMenuToggleDisplay, ToggleDisplayFromIcon));
        if (CanMoveDisplay) powerMenu.Items.Add(PowerMenuItem(s.PowerMenuMoveDisplay, MoveDisplayToNextMonitor));
        powerMenu.Items.Add(new Separator());
        powerMenu.Items.Add(PowerMenuItem(s.PowerMenuQuit, () => FarewellThen(RequestExit)));
        powerMenu.PlacementTarget = powerIconPressed;
        powerMenu.Placement = powerIconPressed == mascotPowerButton
            ? System.Windows.Controls.Primitives.PlacementMode.Right
            : System.Windows.Controls.Primitives.PlacementMode.Bottom;
        powerMenu.IsOpen = true;
    }

    private static MenuItem PowerMenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void ToggleDisplayFromIcon() =>
        SetDisplayModeFromTray(DesktopIconPolicy.ToggledDisplayMode(residentSettings.DisplayMode));
}
