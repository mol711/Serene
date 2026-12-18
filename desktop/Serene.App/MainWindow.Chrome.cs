#nullable enable
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Serene.Desktop;

// F2 (2026-12-15): the designer's window frame. The system title bar is gone (WindowChrome), so the top band
// carries the sidebar toggle, settings, minimize and ×; × goes through Close() and keeps close-to-tray.
public partial class MainWindow
{
    private bool sidebarVisible = true;

    private void InitializeChrome()
    {
        sidebarVisible = settings.LoadSidebarVisible(message => sessionLog.Append("Settings " + message));
        ApplySidebarVisibility();
    }

    private void ApplyChromeStrings()
    {
        MainConversationText.Text = chatStrings.MainConversationTitle;
        ConversationTitleText.Text = chatStrings.MainConversationTitle;
        SetButtonName(ToggleSidebarButton, chatStrings.ToggleSidebarButton);
        SetButtonName(MinimizeWindowButton, chatStrings.MinimizeWindowButton);
        SetButtonName(CloseWindowButton, chatStrings.CloseWindowButton);

        static void SetButtonName(Button button, string name)
        {
            button.ToolTip = name;
            AutomationProperties.SetName(button, name);
        }
    }

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        sidebarVisible = !sidebarVisible;
        ApplySidebarVisibility();
        try { settings.SaveSidebarVisible(sidebarVisible); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sessionLog.Append($"Could not save the sidebar state ({ex.GetType().Name}).");
        }
    }

    // Only the column is hidden: the conversation, the text being typed and the queued messages stay as they are.
    private void ApplySidebarVisibility()
    {
        SidebarPanel.Visibility = sidebarVisible ? Visibility.Visible : Visibility.Collapsed;
        SidebarColumn.Width = sidebarVisible
            ? (GridLength)FindResource("SereneSidebarWidth")
            : new GridLength(0);
    }

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    // A maximized WindowStyle=None window spills past the screen by the resize border; keep the frame visible.
    private void Window_StateChanged(object? sender, EventArgs e)
    {
        WindowRoot.Padding = WindowState == WindowState.Maximized ? new Thickness(10) : new Thickness(6);
    }

    // Children (sidebar, bands) would paint square corners over the rounded inner line: clip them to it.
    private void FrameContent_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double radius = ((CornerRadius)FindResource("SereneInnerCornerRadius")).TopLeft - 1;
        FrameContent.Clip = new System.Windows.Media.RectangleGeometry(
            new Rect(e.NewSize), radius, radius);
    }

    private void SidebarList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressSidebarSelection) return;
        if (MainConversationItem.IsSelected && openSideConversation is not null)
        {
            CloseSideConversation();
            return;
        }
        if (SidebarList.SelectedItem is null && openSideConversation is null)
            MainConversationItem.IsSelected = true;
    }
}
