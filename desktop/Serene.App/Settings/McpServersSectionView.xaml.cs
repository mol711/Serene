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
    private readonly HashSet<string> testingServerIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, McpServerTestResult> lastTestResults = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> messagesExpandedByServerId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, McpServerRunState> previousRunStates = new(StringComparer.Ordinal);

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

            bool isTesting = testingServerIds.Contains(srv.Id);

            var editBtn = CreateSecondaryButton(s.McpServerEditButton);
            editBtn.IsEnabled = !isTesting;
            editBtn.Click += async (_, _) =>
            {
                try { await OpenEditorAsync(srv); }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
                catch (Exception ex) { ShowActionError($"{host.SettingsStrings.McpErrorSaveFailed} ({ex.GetType().Name})"); }
            };
            buttonsPanel.Children.Add(editBtn);

            var testBtn = CreateSecondaryButton(isTesting ? s.McpServerTestingButton : s.McpServerTestButton);
            if (TryFindResource("SettingsMcpInlineButtonMargin") is Thickness testMargin)
                testBtn.Margin = testMargin;
            testBtn.IsEnabled = !isTesting && srv.RunState != McpServerRunState.Starting;
            testBtn.Click += async (_, _) =>
            {
                try { await TestServerAsync(srv.Id); }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
                catch (Exception ex) { ShowActionError($"{host.SettingsStrings.McpErrorStartFailed} ({ex.GetType().Name})"); }
            };
            buttonsPanel.Children.Add(testBtn);

            var restartBtn = CreateSecondaryButton(s.McpServerRestartButton);
            if (TryFindResource("SettingsMcpInlineButtonMargin") is Thickness inlineMargin)
                restartBtn.Margin = inlineMargin;
            restartBtn.IsEnabled = !isTesting && srv.Enabled && srv.RunState != McpServerRunState.Starting;
            restartBtn.Click += async (_, _) =>
            {
                restartBtn.IsEnabled = false;
                lastTestResults.Remove(srv.Id);
                HideActionError();
                try { await host.RestartMcpServerAsync(srv.Id); }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
                catch (Exception ex) { ShowActionError($"{host.SettingsStrings.McpErrorStartFailed} ({ex.GetType().Name})"); }
                finally { Refresh(); }
            };
            buttonsPanel.Children.Add(restartBtn);

            var deleteBtn = CreateSecondaryButton(s.McpServerDeleteButton);
            if (TryFindResource("SettingsMcpInlineButtonMargin") is Thickness delMargin)
                deleteBtn.Margin = delMargin;
            deleteBtn.IsEnabled = !isTesting;
            deleteBtn.Click += async (_, _) =>
            {
                try { await DeleteServerWithConfirmAsync(srv); }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
                catch (Exception ex) { ShowActionError($"{host.SettingsStrings.McpErrorSaveFailed} ({ex.GetType().Name})"); }
            };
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
                lastTestResults.Remove(srv.Id);
                HideActionError();
                try { await host.SetMcpServerEnabledAsync(srv.Id, true); }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
                catch (Exception ex) { ShowActionError($"{host.SettingsStrings.McpErrorSaveFailed} ({ex.GetType().Name})"); }
            };
            enabledCheck.Unchecked += async (_, _) =>
            {
                lastTestResults.Remove(srv.Id);
                HideActionError();
                try { await host.SetMcpServerEnabledAsync(srv.Id, false); }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
                catch (Exception ex) { ShowActionError($"{host.SettingsStrings.McpErrorSaveFailed} ({ex.GetType().Name})"); }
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

            // Row 3: Optional test result, startup/crash error, and last tool failure (U5)
            if (lastTestResults.TryGetValue(srv.Id, out McpServerTestResult? testResult))
            {
                if (testResult.Succeeded)
                {
                    var okText = new TextBlock
                    {
                        Text = s.FormatMcpTestSuccess(testResult.ToolCount, testResult.PingElapsedMs ?? 0)
                    };
                    if (TryFindResource("SettingsFormSuccessTextStyle") is Style okStyle)
                        okText.Style = okStyle;
                    content.Children.Add(okText);
                }
                else if (!string.IsNullOrWhiteSpace(testResult.ErrorMessage) &&
                         (srv.RunState != McpServerRunState.Error ||
                          !string.Equals(srv.LastError, testResult.ErrorMessage, StringComparison.Ordinal)))
                {
                    var testErrText = new TextBlock { Text = testResult.ErrorMessage };
                    if (TryFindResource("SettingsFormErrorTextStyle") is Style testErrStyle)
                        testErrText.Style = testErrStyle;
                    content.Children.Add(testErrText);
                }
            }

            if (srv.RunState == McpServerRunState.Error && !string.IsNullOrWhiteSpace(srv.LastError))
            {
                var errText = new TextBlock { Text = srv.LastError };
                if (TryFindResource("SettingsFormErrorTextStyle") is Style errStyle)
                    errText.Style = errStyle;
                content.Children.Add(errText);
            }

            if (srv.LastToolFailure is not null)
            {
                var toolFailText = new TextBlock
                {
                    Text = s.FormatMcpLastToolFailure(srv.LastToolFailure.ToolName, srv.LastToolFailure.Timestamp)
                };
                if (TryFindResource("SettingsFormErrorTextStyle") is Style toolFailStyle)
                    toolFailText.Style = toolFailStyle;
                content.Children.Add(toolFailText);
            }

            // Row 4: Expandable recent stderr messages (expanded automatically on Error, U5)
            bool transitionedToError = srv.RunState == McpServerRunState.Error &&
                (!previousRunStates.TryGetValue(srv.Id, out McpServerRunState prevState) || prevState != McpServerRunState.Error);
            previousRunStates[srv.Id] = srv.RunState;
            if (transitionedToError)
                messagesExpandedByServerId[srv.Id] = true;

            bool isExpanded = messagesExpandedByServerId.TryGetValue(srv.Id, out bool savedExpanded)
                ? savedExpanded
                : srv.RunState == McpServerRunState.Error;

            var messagesExpander = new Expander
            {
                Header = s.McpServerMessagesHeader,
                IsExpanded = isExpanded
            };
            if (TryFindResource("SettingsMcpExpanderStyle") is Style expanderStyle)
                messagesExpander.Style = expanderStyle;

            string serverIdForToggle = srv.Id;
            messagesExpander.Expanded += (_, _) => messagesExpandedByServerId[serverIdForToggle] = true;
            messagesExpander.Collapsed += (_, _) => messagesExpandedByServerId[serverIdForToggle] = false;

            var logBorder = new Border();
            if (TryFindResource("SettingsMcpLogBorderStyle") is Style logBorderStyle)
                logBorder.Style = logBorderStyle;

            if (srv.RecentStderrLines.Count > 0)
            {
                var logBox = new TextBox
                {
                    Text = string.Join(Environment.NewLine, srv.RecentStderrLines)
                };
                if (TryFindResource("SettingsMcpLogTextBoxStyle") is Style logBoxStyle)
                    logBox.Style = logBoxStyle;
                logBorder.Child = logBox;
            }
            else
            {
                var emptyLogText = new TextBlock { Text = s.McpServerMessagesEmpty };
                if (TryFindResource("SettingsMutedTextStyle") is Style emptyLogStyle)
                    emptyLogText.Style = emptyLogStyle;
                logBorder.Child = emptyLogText;
            }

            messagesExpander.Content = logBorder;
            content.Children.Add(messagesExpander);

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

    private async void AddServer_Click(object sender, RoutedEventArgs e)
    {
        try { await OpenEditorAsync(existing: null); }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
        catch (Exception ex) { ShowActionError($"{host.SettingsStrings.McpErrorSaveFailed} ({ex.GetType().Name})"); }
    }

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
        else if (!string.IsNullOrEmpty(saveResult.ServerId))
        {
            lastTestResults.Remove(saveResult.ServerId);
        }
        Refresh();
    }

    private async Task TestServerAsync(string serverId)
    {
        if (!testingServerIds.Add(serverId))
            return;

        lastTestResults.Remove(serverId);
        HideActionError();
        Refresh();
        try
        {
            McpServerTestResult result = await host.TestMcpServerAsync(serverId);
            lastTestResults[serverId] = result;
        }
        finally
        {
            testingServerIds.Remove(serverId);
            Refresh();
        }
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

        testingServerIds.Remove(srv.Id);
        lastTestResults.Remove(srv.Id);
        messagesExpandedByServerId.Remove(srv.Id);
        previousRunStates.Remove(srv.Id);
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
