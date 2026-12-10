#nullable enable
using System.Drawing;
using Forms = System.Windows.Forms;

namespace Serene.Desktop;

internal sealed record TrayMenuState(bool CanStartRenderer, bool CanStopRenderer);

internal sealed record TrayActions(
    Action OpenChat,
    Action OpenSettings,
    Action StartRenderer,
    Action StopRenderer,
    Action Exit);

// Notification-area icon and its menu. Created and used on the WPF UI thread (WPF pumps the messages it needs).
// Left click opens the chat window; right click shows: open chat, settings, start/stop 3D, exit.
internal sealed class TrayIconService : IDisposable
{
    // NotifyIcon.Text is limited to 63 characters.
    private const int MaxTooltipLength = 63;

    private readonly Forms.NotifyIcon notifyIcon;
    private readonly Forms.ContextMenuStrip menu;
    private readonly Icon icon;
    private readonly bool ownsIcon;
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
        menu.Items.AddRange(new Forms.ToolStripItem[]
        {
            openChat, openSettings, new Forms.ToolStripSeparator(), startRenderer, stopRenderer, new Forms.ToolStripSeparator(), exit
        });
        menu.Opening += (_, _) =>
        {
            TrayMenuState state = getState();
            startRenderer.Enabled = state.CanStartRenderer;
            stopRenderer.Enabled = state.CanStopRenderer;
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
}
