#nullable enable
using System.Windows;
using System.Windows.Controls;

namespace Serene.Desktop.Settings;

// "ショートカットキー": every key and mouse action of Serene and its 3D, with the condition under which it works
// (ShortcutCatalog). Read only.
public partial class ShortcutsSectionView : UserControl
{
    private const double KeyColumnWidth = 150;
    private const double ConditionColumnWidth = 210;

    internal ShortcutsSectionView(ISettingsHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        InitializeComponent();
        SettingsStrings s = host.SettingsStrings;
        SectionTitleText.Text = s.ShortcutsSectionTitle;
        IntroText.Text = s.ShortcutsIntro;
        foreach (ShortcutGroup group in ShortcutCatalog.Groups)
            GroupsPanel.Children.Add(GroupCard(group, s));
    }

    private Border GroupCard(ShortcutGroup group, SettingsStrings s)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = group.Title, Style = Find<Style>("SettingsSubheadingTextStyle") });
        panel.Children.Add(new TextBlock
        {
            Text = group.Note,
            Style = Find<Style>("SettingsMutedTextStyle"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(KeyColumnWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ConditionColumnWidth) });
        AddRow(grid, s.ShortcutsKeyHeader, s.ShortcutsActionHeader, s.ShortcutsConditionHeader, header: true);
        foreach (ShortcutEntry entry in group.Entries)
            AddRow(grid, entry.Keys, entry.Action, entry.Condition, header: false);
        panel.Children.Add(grid);

        return new Border { Style = Find<Style>("SettingsDevCardStyle"), Child = panel };
    }

    private void AddRow(Grid grid, string keys, string action, string condition, bool header)
    {
        int row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string valueStyle = header ? "SettingsLabelTextStyle" : "SettingsValueTextStyle";
        Add(grid, row, 0, keys, header ? valueStyle : "SettingsValueTextStyle", bold: !header);
        Add(grid, row, 1, action, valueStyle, bold: false);
        Add(grid, row, 2, condition, header ? valueStyle : "SettingsMutedTextStyle", bold: false);
    }

    private void Add(Grid grid, int row, int column, string text, string style, bool bold)
    {
        var block = new TextBlock
        {
            Text = text,
            Style = Find<Style>(style),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, column < 2 ? 12 : 0, 3),
            VerticalAlignment = VerticalAlignment.Top
        };
        if (bold) block.FontWeight = FontWeights.SemiBold;
        Grid.SetRow(block, row);
        Grid.SetColumn(block, column);
        grid.Children.Add(block);
    }

    private T Find<T>(string key) where T : class => (T)FindResource(key);
}
