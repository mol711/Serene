#nullable enable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Serene.Desktop.Settings;

namespace Serene.Desktop;

public partial class SettingsWindow : Window
{
    private sealed record NavigationItem(string Key, string Label, Geometry? Icon, UserControl View);

    private readonly ISettingsHost host;
    private readonly StatusSectionView statusView;
    private readonly McpServersSectionView mcpServersView;
    private readonly DeveloperSectionView developerView;
    private readonly List<NavigationItem> navigationItems;

    internal SettingsWindow(ISettingsHost host)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        InitializeComponent();

        SettingsStrings s = host.SettingsStrings;
        Title = s.WindowTitle;

        statusView = new StatusSectionView(host);
        var aiConnectionView = new AiConnectionSectionView(host);
        var modelsPersonasView = new ModelsPersonasSectionView(s);
        mcpServersView = new McpServersSectionView(host);
        developerView = new DeveloperSectionView(host);

        navigationItems = new List<NavigationItem>
        {
            new("status", s.NavStatus, FindGeometry("SettingsIconStatusGeometry"), statusView),
            new("ai-connection", s.NavAiConnection, FindGeometry("SettingsIconAiConnectionGeometry"), aiConnectionView),
            new("models-personas", s.NavModelsPersonas, FindGeometry("SettingsIconModelsPersonasGeometry"), modelsPersonasView),
            new("mcp-servers", s.NavMcpServers, FindGeometry("SettingsIconMcpServersGeometry"), mcpServersView),
            new("developer", s.NavDeveloper, FindGeometry("SettingsIconDeveloperGeometry"), developerView)
        };

        NavigationList.ItemsSource = navigationItems;
        NavigationList.SelectedIndex = 0;

        host.StatusChanged += OnHostStatusChanged;
        host.DeveloperStateChanged += OnHostDeveloperStateChanged;
        host.McpStateChanged += OnHostMcpStateChanged;
    }

    private Geometry? FindGeometry(string resourceKey) =>
        TryFindResource(resourceKey) as Geometry;

    private void OnHostStatusChanged() =>
        _ = Dispatcher.InvokeAsync(() => statusView.Refresh());

    private void OnHostDeveloperStateChanged() =>
        _ = Dispatcher.InvokeAsync(() => developerView.Refresh());

    private void OnHostMcpStateChanged() =>
        _ = Dispatcher.InvokeAsync(() => mcpServersView.Refresh());

    private void NavigationList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavigationList.SelectedItem is NavigationItem item)
            SectionContentHost.Content = item.View;
    }

    private void NavigationList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        if (Keyboard.FocusedElement is ListBoxItem focusedItem)
        {
            focusedItem.IsSelected = true;
            if (focusedItem.DataContext is NavigationItem item)
                SectionContentHost.Content = item.View;
            e.Handled = true;
        }
        else if (NavigationList.SelectedItem is NavigationItem selected)
        {
            SectionContentHost.Content = selected.View;
            e.Handled = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        host.StatusChanged -= OnHostStatusChanged;
        host.DeveloperStateChanged -= OnHostDeveloperStateChanged;
        host.McpStateChanged -= OnHostMcpStateChanged;
        base.OnClosed(e);
    }
}
