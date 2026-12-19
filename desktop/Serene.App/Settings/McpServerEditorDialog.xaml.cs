#nullable enable
using System.Windows;
using System.Windows.Controls;

namespace Serene.Desktop.Settings;

public partial class McpServerEditorDialog : Window
{
    private sealed class EnvRowControls
    {
        public required Grid Container { get; init; }
        public required TextBox NameBox { get; init; }
        public required PasswordBox ValueBox { get; init; }
        public bool WasStored { get; init; }
        public string? OriginalName { get; init; }
    }

    private readonly ISettingsHost host;
    private readonly McpServerStatusSnapshot? existing;
    private readonly List<EnvRowControls> envRows = new();

    internal McpServerSaveRequest? Result { get; private set; }

    internal McpServerEditorDialog(ISettingsHost host, McpServerStatusSnapshot? existing = null)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        this.existing = existing;
        InitializeComponent();
        SereneWindowChrome.Apply(this, showMinimize: false);

        SettingsStrings s = host.SettingsStrings;
        Title = existing is null ? s.McpEditorAddTitle : s.McpEditorEditTitle;
        NameLabelText.Text = s.McpEditorNameLabel;
        NameHintText.Text = s.McpEditorNameHint;
        CommandLabelText.Text = s.McpEditorCommandLabel;
        CommandHintText.Text = s.McpEditorCommandHint;
        ArgsLabelText.Text = s.McpEditorArgsLabel;
        ArgsHintText.Text = s.McpEditorArgsHint;
        EnvLabelText.Text = s.McpEditorEnvLabel;
        EnvHintText.Text = s.McpEditorEnvHint;
        AddEnvButton.Content = s.McpEditorEnvAddButton;
        EnabledCheckBox.Content = s.McpEditorEnabledCheck;
        SaveButton.Content = s.McpEditorSaveButton;
        CancelButton.Content = s.McpEditorCancelButton;

        if (existing is not null)
        {
            NameTextBox.Text = existing.Name;
            CommandTextBox.Text = existing.Command;
            ArgsTextBox.Text = string.Join(Environment.NewLine, existing.Args);
            EnabledCheckBox.IsChecked = existing.Enabled;

            foreach (string envName in existing.EnvNames)
            {
                bool hasSecret = host.HasMcpEnvSecret(existing.Id, envName);
                AddEnvRow(envName, hasSecret);
            }
        }
        else
        {
            EnabledCheckBox.IsChecked = true;
        }
    }

    private void AddEnvRow_Click(object sender, RoutedEventArgs e) => AddEnvRow(initialName: string.Empty, isStored: false);

    private void AddEnvRow(string initialName, bool isStored)
    {
        SettingsStrings s = host.SettingsStrings;
        var grid = new Grid();
        if (TryFindResource("SettingsMcpEnvRowMargin") is Thickness rowMargin)
            grid.Margin = rowMargin;

        grid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = TryFindResource("SettingsMcpEnvNameWidth") is GridLength nameWidth ? nameWidth : GridLength.Auto
        });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameBox = new TextBox
        {
            Text = initialName,
            Tag = s.McpEditorEnvNamePlaceholder
        };
        if (TryFindResource("SettingsFormTextBoxStyle") is Style textStyle)
            nameBox.Style = textStyle;
        Grid.SetColumn(nameBox, 0);
        grid.Children.Add(nameBox);

        var valueBox = new PasswordBox();
        if (TryFindResource("SettingsFormPasswordBoxStyle") is Style passStyle)
            valueBox.Style = passStyle;
        if (TryFindResource("SettingsFormInlineGapMargin") is Thickness gapMargin)
            valueBox.Margin = gapMargin;
        Grid.SetColumn(valueBox, 1);
        grid.Children.Add(valueBox);

        if (isStored)
        {
            var badge = new Border();
            if (TryFindResource("SettingsFormBadgeBorderStyle") is Style badgeBorderStyle)
                badge.Style = badgeBorderStyle;
            if (TryFindResource("SettingsFormInlineGapMargin") is Thickness badgeGap)
                badge.Margin = badgeGap;

            var badgeText = new TextBlock { Text = s.McpEditorEnvStoredBadge };
            if (TryFindResource("SettingsFormBadgeTextStyle") is Style badgeTextStyle)
                badgeText.Style = badgeTextStyle;
            badge.Child = badgeText;
            Grid.SetColumn(badge, 2);
            grid.Children.Add(badge);
        }

        var removeBtn = new Button { Content = s.McpEditorEnvRemoveButton };
        if (TryFindResource("ChatSecondaryButtonStyle") is Style secBtnStyle)
            removeBtn.Style = secBtnStyle;
        if (TryFindResource("SettingsMcpInlineButtonMargin") is Thickness btnMargin)
            removeBtn.Margin = btnMargin;
        Grid.SetColumn(removeBtn, 3);
        grid.Children.Add(removeBtn);

        var row = new EnvRowControls
        {
            Container = grid,
            NameBox = nameBox,
            ValueBox = valueBox,
            WasStored = isStored,
            OriginalName = string.IsNullOrWhiteSpace(initialName) ? null : initialName.Trim()
        };

        removeBtn.Click += (_, _) =>
        {
            envRows.Remove(row);
            EnvRowsPanel.Children.Remove(grid);
        };

        envRows.Add(row);
        EnvRowsPanel.Children.Add(grid);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        SettingsStrings s = host.SettingsStrings;
        ValidationErrorText.Visibility = Visibility.Collapsed;
        ValidationErrorText.Text = string.Empty;

        string name = (NameTextBox.Text ?? string.Empty).Trim();
        string command = (CommandTextBox.Text ?? string.Empty).Trim();

        var args = new List<string>();
        string rawArgs = ArgsTextBox.Text ?? string.Empty;
        foreach (string line in rawArgs.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            args.Add(line.Trim());
        }

        var envNames = new List<string>();
        var secretUpdates = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (EnvRowControls row in envRows)
        {
            string envName = (row.NameBox.Text ?? string.Empty).Trim();
            string typedValue = row.ValueBox.Password ?? string.Empty;

            if (string.IsNullOrEmpty(envName) && string.IsNullOrEmpty(typedValue))
                continue;

            envNames.Add(envName);
            if (!string.IsNullOrEmpty(typedValue))
            {
                secretUpdates[envName] = typedValue;
            }
            else if (!row.WasStored || !string.Equals(row.OriginalName, envName, StringComparison.Ordinal))
            {
                // Newly added or renamed env var with no typed value -> keep empty/unset.
                secretUpdates[envName] = null;
            }
        }

        var existingConfigs = host.GetMcpServers().Select(sv => new McpServerConfig
        {
            Id = sv.Id,
            Name = sv.Name,
            Command = sv.Command,
            Args = sv.Args.ToList(),
            EnvNames = sv.EnvNames.ToList(),
            Enabled = sv.Enabled
        }).ToList();

        var candidate = new McpServerConfig
        {
            Id = existing?.Id ?? string.Empty,
            Name = name,
            Command = command,
            Args = args,
            EnvNames = envNames,
            Enabled = EnabledCheckBox.IsChecked == true
        };

        McpValidationResult validation = McpCommandValidator.ValidateServerConfig(candidate, existingConfigs);
        if (!validation.IsValid)
        {
            ValidationErrorText.Text = s.FormatMcpValidationError(validation.ErrorKind);
            ValidationErrorText.Visibility = Visibility.Visible;
            return;
        }

        // U4 §4 / C-2: Always show full command line and env variable names (never values) in a confirmation dialog.
        string commandLine = McpCommandValidator.FormatCommandLinePreview(command, args);
        string confirmBody = s.FormatMcpSaveConfirm(name, commandLine, envNames);
        MessageBoxResult answer = MessageBox.Show(
            this,
            confirmBody,
            s.McpEditorConfirmTitle,
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes)
            return;

        Result = new McpServerSaveRequest(
            ExistingServerId: existing?.Id,
            Name: name,
            Command: command,
            Args: args,
            EnvNames: envNames,
            SecretEnvUpdates: secretUpdates,
            Enabled: EnabledCheckBox.IsChecked == true);
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
