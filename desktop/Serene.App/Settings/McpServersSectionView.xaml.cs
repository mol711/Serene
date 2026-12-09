#nullable enable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Serene.Desktop.Settings;

public partial class McpServersSectionView : UserControl
{
    private sealed record PolicyOption(McpToolPolicy Policy, string Label);

    private readonly ISettingsHost host;
    private readonly List<PolicyOption> policyOptions;

    internal McpServersSectionView(ISettingsHost host)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        InitializeComponent();

        SettingsStrings s = host.SettingsStrings;
        policyOptions = new List<PolicyOption>
        {
            new(McpToolPolicy.Ask, s.McpPolicyAsk),
            new(McpToolPolicy.AllowForSession, s.McpPolicyAllowForSession),
            new(McpToolPolicy.Deny, s.McpPolicyDeny)
        };

        ApplyStrings();
        Refresh();
    }

    private void ApplyStrings()
    {
        SettingsStrings s = host.SettingsStrings;
        SectionTitleText.Text = s.McpSectionTitle;
        SectionDescriptionText.Text = s.McpSectionDescription;
        AddServerButton.Content = s.McpAddServerButton;
        ServersEmptyText.Text = s.McpServersEmptyMessage;
        ToolsHeadingText.Text = s.McpToolsHeading;
        ToolsDescriptionText.Text = s.McpToolsDescription;
        ToolsEmptyText.Text = s.McpToolsEmptyMessage;
    }

    public void Refresh()
    {
        RenderServers();
        RenderTools();
    }

    private void RenderServers()
    {
        SettingsStrings s = host.SettingsStrings;
        IReadOnlyList<McpServerStatusSnapshot> servers = host.GetMcpServers();

        ServersListPanel.Children.Clear();
        ServersEmptyText.Visibility = servers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (McpServerStatusSnapshot srv in servers)
        {
            var card = new Border();
            if (TryFindResource("SettingsMcpCardStyle") is Style cardStyle)
                card.Style = cardStyle;

            var content = new StackPanel();

            // Row 1: Enabled checkbox + Name + Status + Tool count + Action buttons
            var headerDock = new DockPanel { LastChildFill = true };

            var buttonsPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(buttonsPanel, Dock.Right);

            var editBtn = CreateSecondaryButton(s.McpServerEditButton);
            editBtn.Click += async (_, _) => await OpenEditorAsync(srv);
            buttonsPanel.Children.Add(editBtn);

            var restartBtn = CreateSecondaryButton(s.McpServerRestartButton);
            if (TryFindResource("SettingsMcpInlineButtonMargin") is Thickness inlineMargin)
                restartBtn.Margin = inlineMargin;
            restartBtn.IsEnabled = srv.Enabled && srv.RunState != McpServerRunState.Starting;
            restartBtn.Click += async (_, _) =>
            {
                restartBtn.IsEnabled = false;
                HideActionError();
                await host.RestartMcpServerAsync(srv.Id);
            };
            buttonsPanel.Children.Add(restartBtn);

            var deleteBtn = CreateSecondaryButton(s.McpServerDeleteButton);
            if (TryFindResource("SettingsMcpInlineButtonMargin") is Thickness delMargin)
                deleteBtn.Margin = delMargin;
            deleteBtn.Click += async (_, _) => await DeleteServerWithConfirmAsync(srv);
            buttonsPanel.Children.Add(deleteBtn);

            headerDock.Children.Add(buttonsPanel);

            var leftPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var enabledCheck = new CheckBox
            {
                IsChecked = srv.Enabled,
                VerticalAlignment = VerticalAlignment.Center
            };
            enabledCheck.Checked += async (_, _) =>
            {
                HideActionError();
                await host.SetMcpServerEnabledAsync(srv.Id, true);
            };
            enabledCheck.Unchecked += async (_, _) =>
            {
                HideActionError();
                await host.SetMcpServerEnabledAsync(srv.Id, false);
            };
            leftPanel.Children.Add(enabledCheck);

            var nameText = new TextBlock
            {
                Text = srv.Name,
                FontWeight = FontWeights.SemiBold
            };
            if (TryFindResource("SettingsValueTextStyle") is Style valueStyle)
                nameText.Style = valueStyle;
            if (TryFindResource("SettingsFormInlineGapMargin") is Thickness nameMargin)
                nameText.Margin = nameMargin;
            leftPanel.Children.Add(nameText);

            var dot = new Ellipse { VerticalAlignment = VerticalAlignment.Center };
            if (TryFindResource("SettingsStatusDotSize") is double dotSize)
            {
                dot.Width = dotSize;
                dot.Height = dotSize;
            }
            if (TryFindResource("SettingsFormInlineGapMargin") is Thickness dotMargin)
                dot.Margin = dotMargin;
            (string statusLabel, string dotBrushKey) = ResolveServerStatusPresentation(srv.RunState, s);
            if (TryFindResource(dotBrushKey) is Brush dotBrush)
                dot.Fill = dotBrush;
            leftPanel.Children.Add(dot);

            var statusText = new TextBlock { Text = statusLabel };
            if (TryFindResource("SettingsMutedTextStyle") is Style mutedStyle)
                statusText.Style = mutedStyle;
            if (TryFindResource("SettingsMcpInlineButtonMargin") is Thickness stMargin)
                statusText.Margin = stMargin;
            statusText.VerticalAlignment = VerticalAlignment.Center;
            leftPanel.Children.Add(statusText);

            var countBadge = new Border();
            if (TryFindResource("SettingsFormBadgeBorderStyle") is Style badgeBorderStyle)
                countBadge.Style = badgeBorderStyle;
            if (TryFindResource("SettingsFormInlineGapMargin") is Thickness badgeGap)
                countBadge.Margin = badgeGap;
            var countText = new TextBlock { Text = s.FormatMcpServerToolCount(srv.ToolCount) };
            if (TryFindResource("SettingsFormBadgeTextStyle") is Style badgeTextStyle)
                countText.Style = badgeTextStyle;
            countBadge.Child = countText;
            leftPanel.Children.Add(countBadge);

            headerDock.Children.Add(leftPanel);
            content.Children.Add(headerDock);

            // Row 2: Command summary (never secret env values)
            var commandText = new TextBlock
            {
                Text = McpCommandValidator.FormatCommandSummary(srv.Command, srv.Args)
            };
            if (TryFindResource("SettingsMutedTextStyle") is Style cmdMutedStyle)
                commandText.Style = cmdMutedStyle;
            if (TryFindResource("SettingsMcpRowGapMargin") is Thickness cmdMargin)
                commandText.Margin = cmdMargin;
            content.Children.Add(commandText);

            // Row 3: Optional error message
            if (srv.RunState == McpServerRunState.Error && !string.IsNullOrWhiteSpace(srv.LastError))
            {
                var errText = new TextBlock { Text = srv.LastError };
                if (TryFindResource("SettingsFormErrorTextStyle") is Style errStyle)
                    errText.Style = errStyle;
                content.Children.Add(errText);
            }

            card.Child = content;
            ServersListPanel.Children.Add(card);
        }
    }

    private void RenderTools()
    {
        SettingsStrings s = host.SettingsStrings;
        IReadOnlyList<McpRunningToolSnapshot> tools = host.GetMcpRunningTools();

        ToolsListPanel.Children.Clear();
        ToolsEmptyText.Visibility = tools.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (McpRunningToolSnapshot tool in tools)
        {
            var rowBorder = new Border();
            if (TryFindResource("SettingsStatusRowBorderStyle") is Style rowStyle)
                rowBorder.Style = rowStyle;

            var dock = new DockPanel { LastChildFill = true };

            var policyCombo = new ComboBox
            {
                ItemsSource = policyOptions,
                DisplayMemberPath = nameof(PolicyOption.Label),
                VerticalAlignment = VerticalAlignment.Center
            };
            if (TryFindResource("SettingsFormComboBoxStyle") is Style comboStyle)
                policyCombo.Style = comboStyle;
            if (TryFindResource("SettingsMcpPolicyComboWidth") is double comboWidth)
                policyCombo.Width = comboWidth;
            if (TryFindResource("SettingsFormInlineGapMargin") is Thickness comboMargin)
                policyCombo.Margin = comboMargin;

            int selectedIdx = policyOptions.FindIndex(o => o.Policy == tool.EffectivePolicy);
            policyCombo.SelectedIndex = selectedIdx >= 0 ? selectedIdx : 0;

            string qualifiedName = tool.QualifiedName;
            policyCombo.SelectionChanged += (_, _) =>
            {
                if (policyCombo.SelectedItem is PolicyOption selected)
                {
                    host.SetMcpToolPolicy(qualifiedName, selected.Policy);
                }
            };

            DockPanel.SetDock(policyCombo, Dock.Right);
            dock.Children.Add(policyCombo);

            var infoPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            var toolNameText = new TextBlock
            {
                Text = tool.QualifiedName,
                FontWeight = FontWeights.SemiBold
            };
            if (TryFindResource("SettingsValueTextStyle") is Style valueStyle)
                toolNameText.Style = valueStyle;
            titleRow.Children.Add(toolNameText);

            var hintBadge = new Border();
            if (TryFindResource("SettingsFormBadgeBorderStyle") is Style badgeBorderStyle)
                hintBadge.Style = badgeBorderStyle;
            if (TryFindResource("SettingsFormInlineGapMargin") is Thickness badgeMargin)
                hintBadge.Margin = badgeMargin;

            var hintText = new TextBlock
            {
                Text = tool.ReadOnlyHint == true ? s.McpToolHintReadOnly : s.McpToolHintNotReadOnly
            };
            if (TryFindResource("SettingsFormBadgeTextStyle") is Style badgeTextStyle)
                hintText.Style = badgeTextStyle;
            hintBadge.Child = hintText;
            titleRow.Children.Add(hintBadge);

            infoPanel.Children.Add(titleRow);

            if (!string.IsNullOrWhiteSpace(tool.Description))
            {
                var descText = new TextBlock { Text = tool.Description };
                if (TryFindResource("SettingsMutedTextStyle") is Style mutedStyle)
                    descText.Style = mutedStyle;
                if (TryFindResource("SettingsFormHintMargin") is Thickness hintMargin)
                    descText.Margin = hintMargin;
                infoPanel.Children.Add(descText);
            }

            dock.Children.Add(infoPanel);
            rowBorder.Child = dock;
            ToolsListPanel.Children.Add(rowBorder);
        }
    }

    private async void AddServer_Click(object sender, RoutedEventArgs e) => await OpenEditorAsync(existing: null);

    private async Task OpenEditorAsync(McpServerStatusSnapshot? existing)
    {
        HideActionError();
        var dialog = new McpServerEditorDialog(host, existing)
        {
            Owner = Window.GetWindow(this)
        };
        if (dialog.ShowDialog() != true || dialog.Result is null)
            return;

        McpServerSaveResult saveResult = await host.SaveMcpServerAsync(dialog.Result);
        if (!saveResult.Succeeded)
        {
            string message = saveResult.ValidationError != McpValidationErrorKind.None
                ? host.SettingsStrings.FormatMcpValidationError(saveResult.ValidationError)
                : host.SettingsStrings.McpErrorSaveFailed;
            ShowActionError(message);
        }
        Refresh();
    }

    private async Task DeleteServerWithConfirmAsync(McpServerStatusSnapshot srv)
    {
        HideActionError();
        SettingsStrings s = host.SettingsStrings;
        MessageBoxResult answer = MessageBox.Show(
            Window.GetWindow(this),
            s.FormatMcpDeleteConfirm(srv.Name),
            s.McpServerDeleteConfirmTitle,
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes)
            return;

        await host.DeleteMcpServerAsync(srv.Id);
        Refresh();
    }

    private Button CreateSecondaryButton(string content)
    {
        var button = new Button { Content = content };
        if (TryFindResource("ChatSecondaryButtonStyle") is Style style)
            button.Style = style;
        return button;
    }

    private static (string Label, string DotBrushKey) ResolveServerStatusPresentation(
        McpServerRunState state,
        SettingsStrings s) => state switch
    {
        McpServerRunState.Running => (s.McpServerStatusRunning, "SettingsStatusOkDotBrush"),
        McpServerRunState.Starting => (s.McpServerStatusStarting, "SettingsStatusWarningDotBrush"),
        McpServerRunState.Error => (s.McpServerStatusError, "SettingsStatusErrorDotBrush"),
        _ => (s.McpServerStatusStopped, "SettingsStatusNeutralDotBrush")
    };

    private void ShowActionError(string message)
    {
        ActionErrorText.Text = message;
        ActionErrorText.Visibility = Visibility.Visible;
    }

    private void HideActionError()
    {
        ActionErrorText.Text = string.Empty;
        ActionErrorText.Visibility = Visibility.Collapsed;
    }
}
