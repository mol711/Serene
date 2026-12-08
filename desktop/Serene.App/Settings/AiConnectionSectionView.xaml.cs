#nullable enable
using System.Windows.Controls;

namespace Serene.Desktop.Settings;

public partial class AiConnectionSectionView : UserControl
{
    internal AiConnectionSectionView(SettingsStrings strings)
    {
        InitializeComponent();
        SettingsStrings s = strings ?? SettingsStrings.Default;
        SectionTitleText.Text = s.NavAiConnection;
        PlaceholderText.Text = s.ComingSoonMessage;
    }
}
