#nullable enable
using System.Windows.Controls;

namespace Serene.Desktop.Settings;

public partial class ModelsPersonasSectionView : UserControl
{
    internal ModelsPersonasSectionView(SettingsStrings strings)
    {
        InitializeComponent();
        SettingsStrings s = strings ?? SettingsStrings.Default;
        SectionTitleText.Text = s.NavModelsPersonas;
        PlaceholderText.Text = s.ComingSoonMessage;
    }
}
