#nullable enable
using System.Windows.Controls;

namespace Serene.Desktop.Settings;

public partial class McpServersSectionView : UserControl
{
    internal McpServersSectionView(SettingsStrings strings)
    {
        InitializeComponent();
        SettingsStrings s = strings ?? SettingsStrings.Default;
        SectionTitleText.Text = s.NavMcpServers;
        PlaceholderText.Text = s.ComingSoonMessage;
    }
}
