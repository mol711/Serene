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
    private readonly ModelsPersonasSectionView modelsPersonasView;
    private readonly McpServersSectionView mcpServersView;
    private readonly DeveloperSectionView developerView;
    private readonly ResidentSectionView residentView;
    private readonly List<NavigationItem> navigationItems;

    internal SettingsWindow(ISettingsHost host)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        InitializeComponent();

        SettingsStrings s = host.SettingsStrings;
        Title = s.WindowTitle;
        SereneWindowChrome.Apply(this, showMinimize: true);

        statusView = new StatusSectionView(host);
        var aiConnectionView = new AiConnectionSectionView(host);
        modelsPersonasView = new ModelsPersonasSectionView(host);
        mcpServersView = new McpServersSectionView(host);
        developerView = new DeveloperSectionView(host);
        residentView = new ResidentSectionView(host);
        var voiceView = new VoiceSectionView(host);
        var shortcutsView = new ShortcutsSectionView(host);

        navigationItems = new List<NavigationItem>
        {
            new("status", s.NavStatus, FindGeometry("SettingsIconStatusGeometry"), statusView),
            new("ai-connection", s.NavAiConnection, FindGeometry("SettingsIconAiConnectionGeometry"), aiConnectionView),
            new("models-personas", s.NavModelsPersonas, FindGeometry("SettingsIconModelsPersonasGeometry"), modelsPersonasView),
            new("mcp-servers", s.NavMcpServers, FindGeometry("SettingsIconMcpServersGeometry"), mcpServersView),
            new("resident", s.NavResident, FindGeometry("SettingsIconResidentGeometry"), residentView),
            new("voice", s.NavVoice, FindGeometry("SettingsIconVoiceGeometry"), voiceView),
            new("shortcuts", s.NavShortcuts, FindGeometry("SettingsIconShortcutsGeometry"), shortcutsView),
            new("developer", s.NavDeveloper, FindGeometry("SettingsIconDeveloperGeometry"), developerView)
        };

        NavigationList.ItemsSource = navigationItems;
        NavigationList.SelectedIndex = 0;

        host.StatusChanged += OnHostStatusChanged;
        host.DeveloperStateChanged += OnHostDeveloperStateChanged;
        host.McpStateChanged += OnHostMcpStateChanged;
        host.ModelsPersonasChanged += OnHostModelsPersonasChanged;
    }

    private Geometry? FindGeometry(string resourceKey) =>
        TryFindResource(resourceKey) as Geometry;

    private void OnHostStatusChanged() =>
        _ = Dispatcher.InvokeAsync(() => statusView.Refresh());

    private void OnHostDeveloperStateChanged() =>
        _ = Dispatcher.InvokeAsync(() => developerView.Refresh());

    private void OnHostMcpStateChanged() =>
        _ = Dispatcher.InvokeAsync(() => mcpServersView.Refresh());

    private void OnHostModelsPersonasChanged() =>
        _ = Dispatcher.InvokeAsync(() => modelsPersonasView.Refresh());

    private void NavigationList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavigationList.SelectedItem is NavigationItem item)
            ShowSection(item);
    }

    // Shows a section and brings it up to date, so a section never shows values from before it was hidden.
    private void ShowSection(NavigationItem item)
    {
        SectionContentHost.Content = item.View;
        switch (item.View)
        {
            case StatusSectionView v: v.Refresh(); break;
            case ModelsPersonasSectionView v: v.Refresh(force: true); break;
            case McpServersSectionView v: v.Refresh(); break;
            case DeveloperSectionView v: v.Refresh(); break;
            case VoiceSectionView v: v.Refresh(); break;
            case ResidentSectionView v: v.Refresh(); break;
        }
    }

    // A resident setting changed outside this window (the pomodoro panel's "ウィンドウで表示する").
    internal void RefreshResident() => residentView.Refresh();

    private void NavigationList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        if (Keyboard.FocusedElement is ListBoxItem focusedItem)
        {
            focusedItem.IsSelected = true;
            if (focusedItem.DataContext is NavigationItem item)
                ShowSection(item);
            e.Handled = true;
        }
        else if (NavigationList.SelectedItem is NavigationItem selected)
        {
            ShowSection(selected);
            e.Handled = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        host.StatusChanged -= OnHostStatusChanged;
        host.DeveloperStateChanged -= OnHostDeveloperStateChanged;
        host.McpStateChanged -= OnHostMcpStateChanged;
        host.ModelsPersonasChanged -= OnHostModelsPersonasChanged;
        base.OnClosed(e);
    }
}
