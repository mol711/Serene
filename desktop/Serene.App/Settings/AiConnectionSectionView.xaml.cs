#nullable enable
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Serene.Desktop.Settings;

public partial class AiConnectionSectionView : UserControl
{
    private sealed record ProviderOption(string Id, string Label);

    private readonly ISettingsHost host;
    private readonly List<ProviderOption> providerOptions;
    private readonly List<ProviderOption> taskCliOptions;
    private AiConnectionViewState savedState;
    private bool clearStoredKeyRequested;
    private bool isLoadingState;
    private bool isLoadingTaskState;
    private bool isTesting;
    private CancellationTokenSource? activeTestCts;

    internal AiConnectionSectionView(ISettingsHost host)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        InitializeComponent();

        SettingsStrings s = host.SettingsStrings;
        providerOptions = new List<ProviderOption>
        {
            new(AiProviderIds.Gemini, s.AiProviderOptionGemini),
            new(AiProviderIds.OpenAiCompatible, s.AiProviderOptionOpenAiCompatible),
            new(AiProviderIds.ClaudeCli, s.AiProviderOptionClaudeCli),
            new(AiProviderIds.CodexCli, s.AiProviderOptionCodexCli),
            new(AiProviderIds.AntigravityCli, s.AiProviderOptionAntigravityCli)
        };
        ProviderComboBox.ItemsSource = providerOptions;

        taskCliOptions = new List<ProviderOption>
        {
            new(TaskCliIds.Antigravity, s.TasksCliOptionAntigravity)
        };
        TasksCliComboBox.ItemsSource = taskCliOptions;

        ApplyStrings();
        savedState = host.GetAiConnectionState();
        LoadStateIntoForm(savedState);
        LoadTaskStateIntoForm(host.GetTaskSettingsState());
        Unloaded += OnUnloaded;
    }

    private void ApplyStrings()
    {
        SettingsStrings s = host.SettingsStrings;
        SectionTitleText.Text = s.AiSectionTitle;
        ProviderLabelText.Text = s.AiProviderLabel;
        EndpointLabelText.Text = s.AiEndpointLabel;
        ModelLabelText.Text = s.AiModelLabel;
        ApiKeyLabelText.Text = s.AiApiKeyLabel;
        ClearApiKeyButton.Content = s.AiApiKeyClearButton;
        TimeoutLabelText.Text = s.AiTimeoutLabel;
        TimeoutUnitText.Text = s.AiTimeoutUnit;
        TestConnectionButton.Content = s.AiTestButton;
        SaveButton.Content = s.AiSaveButton;
        RevertButton.Content = s.AiRevertButton;
        TasksSectionTitleText.Text = s.TasksSectionTitle;
        TasksEnabledCheckBox.Content = s.TasksEnableCheck;
        TasksEnableHintText.Text = s.TasksEnableHint;
        TasksIdleSearchCheckBox.Content = s.TasksIdleSearchCheck;
        TasksIdleSearchHintText.Text = s.TasksIdleSearchHint;
        TasksCliLabelText.Text = s.TasksCliLabel;
        TasksCliHintText.Text = s.TasksCliHint;
        TasksWorkspaceLabelText.Text = s.TasksWorkspaceLabel;
        TasksWorkspaceHintText.Text = s.TasksWorkspaceHint;
        OpenTaskWorkspaceButton.Content = s.TasksOpenWorkspaceButton;
        ChooseTaskWorkspaceButton.Content = s.TasksChooseWorkspaceButton;
        ResetTaskWorkspaceButton.Content = s.TasksResetWorkspaceButton;
    }

    private void LoadTaskStateIntoForm(TaskSettingsViewState state)
    {
        isLoadingTaskState = true;
        try
        {
            TasksEnabledCheckBox.IsChecked = state.Enabled;
            TasksIdleSearchCheckBox.IsChecked = state.IdleSearchEnabled;
            int cliIndex = taskCliOptions.FindIndex(
                o => string.Equals(o.Id, state.Cli, StringComparison.OrdinalIgnoreCase));
            TasksCliComboBox.SelectedIndex = cliIndex >= 0 ? cliIndex : 0;
            TasksWorkspacePathTextBox.Text = state.WorkspacePath;
            ResetTaskWorkspaceButton.IsEnabled = state.WorkspaceIsCustom;
            TasksRestartNoticeText.Text = string.Empty;
            TasksRestartNoticeText.Visibility = Visibility.Collapsed;
            TasksFeedbackText.Text = string.Empty;
            TasksFeedbackText.Visibility = Visibility.Collapsed;
        }
        finally
        {
            isLoadingTaskState = false;
        }
    }

    private string SelectedTaskCliId =>
        (TasksCliComboBox.SelectedItem as ProviderOption)?.Id ?? TaskCliIds.Antigravity;

    private void SaveTaskSettingsFromControls()
    {
        if (isLoadingTaskState) return;
        bool enabled = TasksEnabledCheckBox.IsChecked == true;
        bool idleSearchEnabled = TasksIdleSearchCheckBox.IsChecked == true;
        TaskSettingsSaveResult result = host.SaveTaskSettings(new TaskSettingsSaveRequest(enabled, SelectedTaskCliId, idleSearchEnabled));

        TasksFeedbackText.Text = result.Message;
        string brushKey = result.Succeeded ? "SettingsStatusOkTextBrush" : "SettingsStatusErrorTextBrush";
        if (TryFindResource(brushKey) is Brush brush)
            TasksFeedbackText.Foreground = brush;
        TasksFeedbackText.Visibility = Visibility.Visible;

        if (result.Succeeded && result.RestartRequired)
        {
            TasksRestartNoticeText.Text = host.SettingsStrings.TasksRestartRequiredNotice;
            TasksRestartNoticeText.Visibility = Visibility.Visible;
        }
        else
        {
            TasksRestartNoticeText.Text = string.Empty;
            TasksRestartNoticeText.Visibility = Visibility.Collapsed;
        }
    }

    private void TasksEnabledCheckBox_Changed(object sender, RoutedEventArgs e) => SaveTaskSettingsFromControls();

    private void TasksIdleSearchCheckBox_Changed(object sender, RoutedEventArgs e) => SaveTaskSettingsFromControls();

    private void TasksCliComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => SaveTaskSettingsFromControls();

    // A folder the user picks (2026-12-15). The host refuses folders that hold Serene's own files, drives, the whole
    // user profile, Windows folders and folders with their own .git or .agents.
    private void ChooseTaskWorkspace_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = host.SettingsStrings.TasksWorkspaceLabel,
            InitialDirectory = TasksWorkspacePathTextBox.Text
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        ApplyTaskWorkspaceResult(host.SetTaskWorkspace(dialog.FolderName));
    }

    private void ResetTaskWorkspace_Click(object sender, RoutedEventArgs e) =>
        ApplyTaskWorkspaceResult(host.SetTaskWorkspace(null));

    private void ApplyTaskWorkspaceResult(TaskSettingsSaveResult result)
    {
        if (result.Succeeded) LoadTaskStateIntoForm(host.GetTaskSettingsState());
        TasksFeedbackText.Text = result.Message;
        string brushKey = result.Succeeded ? "SettingsStatusOkTextBrush" : "SettingsStatusErrorTextBrush";
        if (TryFindResource(brushKey) is Brush brush)
            TasksFeedbackText.Foreground = brush;
        TasksFeedbackText.Visibility = Visibility.Visible;
    }

    private void OpenTaskWorkspace_Click(object sender, RoutedEventArgs e)
    {
        Window? owner = Window.GetWindow(this);
        if (owner is not null)
            host.OpenTaskWorkspaceFolder(owner);
    }

    private void LoadStateIntoForm(AiConnectionViewState state)
    {
        isLoadingState = true;
        try
        {
            savedState = state;
            clearStoredKeyRequested = false;

            int providerIndex = providerOptions.FindIndex(
                o => string.Equals(o.Id, state.ProviderId, StringComparison.Ordinal));
            ProviderComboBox.SelectedIndex = providerIndex >= 0 ? providerIndex : 0;

            EndpointTextBox.Text = state.Endpoint ?? string.Empty;
            ModelTextBox.Text = state.Model ?? string.Empty;
            ApiKeyPasswordBox.Clear();
            TimeoutTextBox.Text = state.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);

            ClearValidationErrors();
            HideTimeoutNotice();
            HideTestResult();
            UpdateProviderDependentUi();
        }
        finally
        {
            isLoadingState = false;
        }
    }

    private string SelectedProviderId =>
        (ProviderComboBox.SelectedItem as ProviderOption)?.Id ?? AiProviderIds.Gemini;

    private void UpdateProviderDependentUi()
    {
        SettingsStrings s = host.SettingsStrings;
        string providerId = SelectedProviderId;
        bool isOpenAi = string.Equals(providerId, AiProviderIds.OpenAiCompatible, StringComparison.Ordinal);

        EndpointTextBox.Tag = ModelProviderFactory.GetDefaultEndpoint(providerId);
        ModelTextBox.Tag = ModelProviderFactory.GetDefaultModel(providerId);
        EndpointHintText.Text = isOpenAi ? s.AiEndpointHintOpenAi : s.AiEndpointHintGemini;
        ModelHintText.Text = providerId switch
        {
            AiProviderIds.OpenAiCompatible => s.AiModelHintOpenAi,
            AiProviderIds.ClaudeCli => s.AiModelHintClaudeCli,
            AiProviderIds.CodexCli => s.AiModelHintCodexCli,
            AiProviderIds.AntigravityCli => s.AiModelHintAntigravityCli,
            _ => s.AiModelHintGemini
        };

        bool isCli = AiProviderIds.IsCli(providerId);
        CliHintText.Text = providerId switch
        {
            AiProviderIds.ClaudeCli => s.AiCliHintClaude,
            AiProviderIds.CodexCli => s.AiCliHintCodex,
            AiProviderIds.AntigravityCli => s.AiCliHintAntigravity,
            _ => string.Empty
        };
        CliHintText.Visibility = isCli ? Visibility.Visible : Visibility.Collapsed;
        EndpointPanel.Visibility = isCli ? Visibility.Collapsed : Visibility.Visible;
        ApiKeyPanel.Visibility = isCli ? Visibility.Collapsed : Visibility.Visible;

        UpdateApiKeyStatusUi();
    }

    private void UpdateApiKeyStatusUi()
    {
        SettingsStrings s = host.SettingsStrings;
        string providerId = SelectedProviderId;
        bool isOpenAi = string.Equals(providerId, AiProviderIds.OpenAiCompatible, StringComparison.Ordinal);
        bool hasTypedKey = !string.IsNullOrWhiteSpace(ApiKeyPasswordBox.Password);
        bool hasStoredKey = savedState.ApiKeySource == ApiKeySource.Stored;

        ClearApiKeyButton.Visibility = hasStoredKey && !clearStoredKeyRequested
            ? Visibility.Visible
            : Visibility.Collapsed;

        string statusText;
        string foregroundBrushKey = "SettingsBadgeTextBrush";

        if (hasTypedKey)
        {
            statusText = s.AiApiKeyStatusPendingNew;
        }
        else if (clearStoredKeyRequested)
        {
            statusText = s.AiApiKeyStatusPendingClear;
            foregroundBrushKey = "SettingsStatusWarningTextBrush";
        }
        else if (savedState.SecretsDecryptionFailed)
        {
            statusText = s.AiApiKeyStatusDecryptionFailed;
            foregroundBrushKey = "SettingsStatusErrorTextBrush";
        }
        else if (savedState.ApiKeySource == ApiKeySource.Stored)
        {
            statusText = s.AiApiKeyStatusStored;
            foregroundBrushKey = "SettingsStatusOkTextBrush";
        }
        else if (!isOpenAi && IsGeminiEnvironmentKeyPresent())
        {
            statusText = s.AiApiKeyStatusEnvironment;
        }
        else
        {
            statusText = isOpenAi ? s.AiApiKeyStatusOptional : s.AiApiKeyStatusNotSet;
        }

        ApiKeyStatusText.Text = statusText;
        if (TryFindResource(foregroundBrushKey) is Brush brush)
            ApiKeyStatusText.Foreground = brush;
    }

    private static bool IsGeminiEnvironmentKeyPresent() =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(GeminiModelProvider.ApiKeyEnvironmentVariable));

    private bool TryBuildValidatedRequest(out AiConnectionSaveRequest? request)
    {
        SettingsStrings s = host.SettingsStrings;
        ClearValidationErrors();
        bool valid = true;

        string providerId = SelectedProviderId;
        bool isCli = AiProviderIds.IsCli(providerId);
        string? endpointInput = isCli ? null : AiConnectionSettings.NormalizeOptionalText(EndpointTextBox.Text);
        string effectiveEndpoint = endpointInput ?? ModelProviderFactory.GetDefaultEndpoint(providerId);

        AiEndpointValidationResult? endpointResult = isCli ? null : AiEndpointValidator.Validate(effectiveEndpoint);
        if (endpointResult is { IsValid: false })
        {
            EndpointErrorText.Text = AiConnectionTester.FormatEndpointError(endpointResult.ErrorKind, s);
            EndpointErrorText.Visibility = Visibility.Visible;
            valid = false;
        }

        if (!int.TryParse(TimeoutTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int timeoutSeconds) ||
            timeoutSeconds < AiConnectionSettings.MinTimeoutSeconds ||
            timeoutSeconds > AiConnectionSettings.MaxTimeoutSeconds)
        {
            TimeoutErrorText.Text = s.AiErrorTimeoutInvalid;
            TimeoutErrorText.Visibility = Visibility.Visible;
            valid = false;
        }

        if (!valid)
        {
            request = null;
            return false;
        }

        string? modelInput = AiConnectionSettings.NormalizeOptionalText(ModelTextBox.Text);
        string? newApiKey = isCli || string.IsNullOrWhiteSpace(ApiKeyPasswordBox.Password)
            ? null
            : ApiKeyPasswordBox.Password.Trim();

        request = new AiConnectionSaveRequest(
            ProviderId: providerId,
            Endpoint: endpointInput,
            Model: modelInput,
            TimeoutSeconds: timeoutSeconds,
            NewApiKey: newApiKey,
            ClearStoredApiKey: !isCli && clearStoredKeyRequested && newApiKey is null);
        return true;
    }

    private void ClearValidationErrors()
    {
        EndpointErrorText.Text = string.Empty;
        EndpointErrorText.Visibility = Visibility.Collapsed;
        TimeoutErrorText.Text = string.Empty;
        TimeoutErrorText.Visibility = Visibility.Collapsed;
    }

    private void HideTimeoutNotice()
    {
        TimeoutNoticeText.Text = string.Empty;
        TimeoutNoticeText.Visibility = Visibility.Collapsed;
    }

    private void ShowTimeoutNotice(string message)
    {
        TimeoutNoticeText.Text = message;
        TimeoutNoticeText.Visibility = Visibility.Visible;
    }

    private void HideTestResult()
    {
        TestResultText.Text = string.Empty;
        TestResultCard.Visibility = Visibility.Collapsed;
    }

    private void ShowTestResult(string message, string foregroundBrushKey)
    {
        TestResultText.Text = message;
        if (TryFindResource(foregroundBrushKey) is Brush brush)
            TestResultText.Foreground = brush;
        TestResultCard.Visibility = Visibility.Visible;
    }

    private void ShowSaveFeedback(string message, bool isError)
    {
        SaveFeedbackText.Text = message;
        string brushKey = isError ? "SettingsStatusErrorTextBrush" : "SettingsStatusOkTextBrush";
        if (TryFindResource(brushKey) is Brush brush)
            SaveFeedbackText.Foreground = brush;
        SaveFeedbackText.Visibility = Visibility.Visible;
    }

    private void HideSaveFeedback()
    {
        SaveFeedbackText.Text = string.Empty;
        SaveFeedbackText.Visibility = Visibility.Collapsed;
    }

    private void ProviderComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isLoadingState) return;
        ClearValidationErrors();
        HideTestResult();
        HideSaveFeedback();
        UpdateProviderDependentUi();
    }

    private void EndpointTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (isLoadingState) return;
        EndpointErrorText.Visibility = Visibility.Collapsed;
        HideSaveFeedback();
    }

    private void TimeoutTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (isLoadingState) return;
        TimeoutErrorText.Visibility = Visibility.Collapsed;
        HideTimeoutNotice();
        HideSaveFeedback();
    }

    private void ApiKeyPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (isLoadingState) return;
        if (!string.IsNullOrEmpty(ApiKeyPasswordBox.Password))
            clearStoredKeyRequested = false;
        HideSaveFeedback();
        UpdateApiKeyStatusUi();
    }

    private void ClearApiKey_Click(object sender, RoutedEventArgs e)
    {
        clearStoredKeyRequested = true;
        ApiKeyPasswordBox.Clear();
        HideSaveFeedback();
        UpdateApiKeyStatusUi();
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        if (isTesting) return;
        HideSaveFeedback();

        if (!TryBuildValidatedRequest(out AiConnectionSaveRequest? draft) || draft is null)
            return;

        SettingsStrings s = host.SettingsStrings;
        isTesting = true;
        TestConnectionButton.IsEnabled = false;
        TestConnectionButton.Content = s.AiTestingButton;
        HideTestResult();

        activeTestCts?.Cancel();
        activeTestCts?.Dispose();
        activeTestCts = new CancellationTokenSource();
        CancellationToken token = activeTestCts.Token;

        try
        {
            AiConnectionTestResult result = await host.TestAiConnectionAsync(draft, token);
            if (!result.Succeeded)
            {
                ShowTestResult(result.Message, "SettingsStatusErrorTextBrush");
            }
            else if (result.FormatOk)
            {
                ShowTestResult(result.Message, "SettingsStatusOkTextBrush");
            }
            else
            {
                ShowTestResult(result.Message, "SettingsStatusWarningTextBrush");
            }
        }
        catch (OperationCanceledException)
        {
            ShowTestResult(s.AiTestFailedCancelled, "SettingsMutedTextBrush");
        }
        finally
        {
            isTesting = false;
            TestConnectionButton.Content = s.AiTestButton;
            TestConnectionButton.IsEnabled = true;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        HideSaveFeedback();
        if (!TryBuildValidatedRequest(out AiConnectionSaveRequest? request) || request is null)
            return;

        AiConnectionSaveResult result = host.SaveAiConnection(request);
        if (!result.Succeeded)
        {
            ShowSaveFeedback(result.Message, isError: true);
            return;
        }

        LoadStateIntoForm(host.GetAiConnectionState());
        if (result.TimeoutRestartRequired)
        {
            ShowTimeoutNotice(host.SettingsStrings.AiTimeoutRestartRequiredNotice);
        }
        ShowSaveFeedback(result.Message, isError: false);
    }

    private void Revert_Click(object sender, RoutedEventArgs e)
    {
        LoadStateIntoForm(host.GetAiConnectionState());
        ShowSaveFeedback(host.SettingsStrings.AiRevertedMessage, isError: false);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        activeTestCts?.Cancel();
        activeTestCts?.Dispose();
        activeTestCts = null;
    }
}
