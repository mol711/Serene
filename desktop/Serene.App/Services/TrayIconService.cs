#nullable enable
using System.Drawing;
using Serene.Shared.Contract;
using Forms = System.Windows.Forms;

namespace Serene.Desktop;

// DisplayMode: the chosen display (DisplayModes), checked in the "表示" submenu.
internal sealed record TrayMenuState(bool CanStartRenderer, bool CanStopRenderer, string DisplayMode, bool CanMoveDisplay);

internal sealed record TrayActions(
    Action OpenChat,
    Action OpenSettings,
    Action StartRenderer,
    Action StopRenderer,
    Action<string> SetDisplayMode,
    Action MoveDisplay,
    Action Exit);

// Notification-area icon and its menu. Created and used on the WPF UI thread (WPF pumps the messages it needs).
// Left click opens the chat window; right click shows: open chat, settings, start/stop 3D, display mode, exit.
internal sealed class TrayIconService : IDisposable
{
    // NotifyIcon.Text is limited to 63 characters.
    private const int MaxTooltipLength = 63;

    private readonly Forms.NotifyIcon notifyIcon;
    private readonly Forms.ContextMenuStrip menu;
    private Icon icon;
    private bool ownsIcon;
    private bool disposed;

    public TrayIconService(SettingsStrings strings, Func<TrayMenuState> getState, TrayActions actions)
    {
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(getState);
        ArgumentNullException.ThrowIfNull(actions);

        menu = new Forms.ContextMenuStrip();
        var openChat = new Forms.ToolStripMenuItem(strings.TrayOpenChat, null, (_, _) => actions.OpenChat());
        openChat.Font = new Font(openChat.Font, System.Drawing.FontStyle.Bold);
        var openSettings = new Forms.ToolStripMenuItem(strings.TrayOpenSettings, null, (_, _) => actions.OpenSettings());
        var startRenderer = new Forms.ToolStripMenuItem(strings.TrayStartRenderer, null, (_, _) => actions.StartRenderer());
        var stopRenderer = new Forms.ToolStripMenuItem(strings.TrayStopRenderer, null, (_, _) => actions.StopRenderer());
        var exit = new Forms.ToolStripMenuItem(strings.TrayExit, null, (_, _) => actions.Exit());
        var display = new Forms.ToolStripMenuItem(strings.TrayDisplayMenu);
        var displayItems = new (string Mode, Forms.ToolStripMenuItem Item)[]
        {
            (DisplayModes.Room, new Forms.ToolStripMenuItem(strings.TrayDisplayRoom)),
            (DisplayModes.Wallpaper, new Forms.ToolStripMenuItem(strings.TrayDisplayWallpaper)),
            (DisplayModes.Mascot, new Forms.ToolStripMenuItem(strings.TrayDisplayMascot)),
        };
        foreach ((string mode, Forms.ToolStripMenuItem item) in displayItems)
        {
            item.Click += (_, _) => actions.SetDisplayMode(mode);
            display.DropDownItems.Add(item);
        }
        // The wallpaper or the mascot to the next monitor (shown only with two or more monitors).
        var moveDisplay = new Forms.ToolStripMenuItem(strings.TrayMoveDisplay, null, (_, _) => actions.MoveDisplay());
        var moveSeparator = new Forms.ToolStripSeparator();
        display.DropDownItems.Add(moveSeparator);
        display.DropDownItems.Add(moveDisplay);
        menu.Items.AddRange(new Forms.ToolStripItem[]
        {
            openChat, openSettings, new Forms.ToolStripSeparator(), startRenderer, stopRenderer, display,
            new Forms.ToolStripSeparator(), exit
        });
        menu.Opening += (_, _) =>
        {
            TrayMenuState state = getState();
            startRenderer.Enabled = state.CanStartRenderer;
            stopRenderer.Enabled = state.CanStopRenderer;
            foreach ((string mode, Forms.ToolStripMenuItem item) in displayItems)
                item.Checked = mode == state.DisplayMode;
            moveDisplay.Visible = moveSeparator.Visible = Forms.Screen.AllScreens.Length > 1;
            moveDisplay.Enabled = state.CanMoveDisplay;
        };

        (icon, ownsIcon) = LoadIcon();
        string tooltip = strings.TrayTooltip;
        notifyIcon = new Forms.NotifyIcon
        {
            Icon = icon,
            Text = tooltip.Length > MaxTooltipLength ? tooltip[..MaxTooltipLength] : tooltip,
            ContextMenuStrip = menu,
            Visible = true
        };
        notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) actions.OpenChat();
        };
    }

    public void ShowNotice(string title, string text)
    {
        if (disposed) return;
        notifyIcon.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.Info);
    }

    // Swaps in the character's icon (an .ico path); null goes back to the app's own icon.
    public void SetIcon(string? iconPath)
    {
        if (disposed) return;
        (Icon next, bool owned) = iconPath is null ? LoadIcon() : LoadIconFile(iconPath);
        Icon previous = icon;
        bool ownedPrevious = ownsIcon;
        notifyIcon.Icon = next;
        icon = next;
        ownsIcon = owned;
        if (ownedPrevious) previous.Dispose();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        notifyIcon.Visible = false;
        notifyIcon.Dispose();
        menu.Dispose();
        if (ownsIcon) icon.Dispose();
    }

    // Uses the executable's own icon so the tray matches the taskbar; falls back to the system app icon.
    private static (Icon Icon, bool Owned) LoadIcon()
    {
        try
        {
            if (Environment.ProcessPath is string path && Icon.ExtractAssociatedIcon(path) is Icon extracted)
                return (extracted, true);
        }
        catch (Exception ex) when (ex is ArgumentException or System.IO.IOException or System.ComponentModel.Win32Exception) { }
        return (SystemIcons.Application, false);
    }

    // The size the notification area draws (16 px at 100 %, larger with display scaling).
    private static (Icon Icon, bool Owned) LoadIconFile(string path)
    {
        try { return (new Icon(path, Forms.SystemInformation.SmallIconSize), true); }
        catch (Exception ex) when (ex is ArgumentException or System.IO.IOException or UnauthorizedAccessException) { }
        return LoadIcon();
    }
}
