#nullable enable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Serene.Desktop.Settings;

public partial class StatusSectionView : UserControl
{
    private readonly ISettingsHost host;

    internal StatusSectionView(ISettingsHost host)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        InitializeComponent();
        ApplyStrings();
        Refresh();
    }

    public void Refresh()
    {
        SettingsStatusPresentation presentation = SettingsStatusFormatter.Format(host.GetStatusInput(), host.SettingsStrings);

        ApplyRow(AgentStatusDot, AgentStatusText, presentation.Agent);
        ApplyRow(UnityStatusDot, UnityStatusText, presentation.Unity);
        ApplyRow(AiConnectionDot, AiConnectionText, presentation.AiConnection);
        ApplyRow(McpServersDot, McpServersText, presentation.McpServers);
        PersonaModelText.Text = presentation.PersonaAndModel.Text;

        LastErrorText.Text = presentation.LastError.Text;
        bool hasError = presentation.LastError.Tone == StatusTone.Error;
        LastErrorDot.Visibility = hasError ? Visibility.Visible : Visibility.Collapsed;
        string errorTextBrushKey = hasError ? "SettingsStatusErrorTextBrush" : "SettingsMutedTextBrush";
        if (TryFindResource(errorTextBrushKey) is Brush errorTextBrush)
            LastErrorText.Foreground = errorTextBrush;

        RestartAgentButton.IsEnabled = !host.IsAgentRestarting;
    }

    private void ApplyStrings()
    {
        SettingsStrings s = host.SettingsStrings;
        SectionTitleText.Text = s.StatusSectionTitle;
        AgentLabelText.Text = s.StatusAgentLabel;
        UnityLabelText.Text = s.StatusUnityLabel;
        AiConnectionLabelText.Text = s.StatusAiConnectionLabel;
        McpServersLabelText.Text = s.StatusMcpServersLabel;
        PersonaModelLabelText.Text = s.StatusPersonaModelLabel;
        LastErrorLabelText.Text = s.StatusLastErrorLabel;
        OpenLogFolderButton.Content = s.OpenLogFolderButton;
        RestartAgentButton.Content = s.RestartAgentButton;
    }

    private void ApplyRow(Ellipse dot, TextBlock textBlock, StatusRowPresentation row)
    {
        textBlock.Text = row.Text;
        string brushKey = row.Tone switch
        {
            StatusTone.Ok => "SettingsStatusOkDotBrush",
            StatusTone.Warning => "SettingsStatusWarningDotBrush",
            StatusTone.Error => "SettingsStatusErrorDotBrush",
            _ => "SettingsStatusNeutralDotBrush"
        };
        if (TryFindResource(brushKey) is Brush brush)
            dot.Fill = brush;

        string textBrushKey = row.Tone == StatusTone.Error ? "SettingsStatusErrorTextBrush" : "SettingsValueTextBrush";
        if (TryFindResource(textBrushKey) is Brush textBrush)
            textBlock.Foreground = textBrush;
    }

    private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
    {
        Window? owner = Window.GetWindow(this);
        if (owner is not null)
            host.OpenLogFolder(owner);
    }

    private async void RestartAgent_Click(object sender, RoutedEventArgs e)
    {
        RestartAgentButton.IsEnabled = false;
        try
        {
            await host.RestartAgentAsync();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
        }
        finally
        {
            Refresh();
        }
    }
}
