#nullable enable
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// Chat UI view orchestration (A7, U4, U5): loads Strings/Chat.ja.json, displays history copy (§5.4),
// shows waiting state & queued user messages while waiting, maps §5.6 errors with retry availability,
// and reflects §8 Agent lifecycle.
public partial class MainWindow
{
    private ChatStrings chatStrings = ChatStrings.Default;
    private ChatPersonaViewState? personaViewState;
    private ChatTurnController? dialogueController;
    private string assistantDisplayName = ChatStrings.Default.SenderAssistant;
    private AgentSessionStatus currentAgentStatus = AgentSessionStatus.Starting;
    private bool isUsingTool;
    private bool personaLookApplied;
    private string? activeApprovalRequestId;
    private string? activeTaskApprovalRequestId;
    private DateTimeOffset? activeTaskStartedAt;
    private DispatcherTimer? taskElapsedTimer;
    private DispatcherTimer? taskBarHideTimer;
    private CancellationTokenSource? activeDialogueCts;
    private string? deferredSidePersonaId;

    private bool isWaitingForReply => dialogueController?.IsWaitingForReply ?? false;

    private void StartAgentIntegration()
    {
        chatStrings = ChatStrings.LoadDefault(log: message => sessionLog.Append("ChatStrings " + message));
        personaViewState = new ChatPersonaViewState(
            personaStore,
            chatStrings,
            log: message => sessionLog.Append("PersonaStore " + message));

        dialogueController = new ChatTurnController(
            sendDialogueAsync: SendDialogueRequestToAgentAsync,
            isAgentReady: () => currentAgentStatus == AgentSessionStatus.Ready,
            hasPendingPersonaSwitch: () => agentCoordinator.HasPendingPersonaSwitch,
            strings: chatStrings,
            initialPersonaId: activePersonaId,
            initialAssistantDisplayName: assistantDisplayName,
            currentAgentPersonaId: () => agentCoordinator.CurrentPersonaId,
            isOtherTurnBusy: IsAnySideTurnBusy);

        dialogueController.StateChanged += SyncDialogueUiState;
        dialogueController.TurnStarted += HandleDialogueTurnStarted;
        dialogueController.ScrollToBottomRequested += ScrollChatToBottom;
        dialogueController.ErrorShown += presentation => RecordStatusError(presentation.Message);
        dialogueController.PersonaSwitchDeferred += HandleDeferredPersonaSwitch;
        StartMascotBubble(dialogueController);

        ChatMessagesList.ItemsSource = dialogueController.Messages;
        InitializeSideChats();
        ApplyChatStrings();
        ApplyPersonaSnapshot(personaViewState.LoadPersona(activePersonaId), announceSwitch: false);

        agentRuntime.StatusChanged += status => Dispatcher.InvokeAsync(() => ShowAgentStatus(status));
        agentCoordinator.ActionResultSent += result => Dispatcher.InvokeAsync(() => ShowActionResult(result));
        agentCoordinator.PersonaChanged += personaId => Dispatcher.InvokeAsync(() => HandlePersonaChanged(personaId));
        agentCoordinator.ModelGenerateCompleted += error => Dispatcher.InvokeAsync(() => HandleModelGenerateCompleted(error));
        agentCoordinator.ToolUsageChanged += usingTool => Dispatcher.InvokeAsync(() => ShowToolUsageStatus(usingTool));
        agentCoordinator.TaskReportPresenter = (reply, personaId) =>
            Dispatcher.InvokeAsync(() => HandleTaskReportReceived(reply, personaId)).Task;
        mcpServerManager.ApprovalGate.ApprovalRequested += req => Dispatcher.InvokeAsync(() => ShowToolApprovalCard(req));
        mcpServerManager.ApprovalGate.ApprovalClosed += requestId => Dispatcher.InvokeAsync(() => HideToolApprovalCard(requestId));
        agentTaskManager.TaskApprovalRequested += req => Dispatcher.InvokeAsync(() => ShowTaskApprovalCard(req));
        agentTaskManager.TaskApprovalClosed += requestId => Dispatcher.InvokeAsync(() => HideTaskApprovalCard(requestId));
        agentTaskManager.TaskStatusChanged += snapshot => Dispatcher.InvokeAsync(() => UpdateTaskStatusBar(snapshot));
        ShowAgentStatus(AgentSessionStatus.Starting);
        agentRuntime.Start();
    }

    private void ApplyChatStrings()
    {
        SendDialogueButton.ToolTip = chatStrings.SendButton;
        AutomationProperties.SetName(SendDialogueButton, chatStrings.SendButton);
        ApplyChromeStrings();
        ApplySideChatStrings();
        RetryDialogueButton.Content = chatStrings.RetryButton;
        OpenSettingsButton.ToolTip = chatStrings.OpenSettingsButton;
        AutomationProperties.SetName(OpenSettingsButton, chatStrings.OpenSettingsButton);
        DialogueInput.Tag = chatStrings.InputPlaceholder;
        EmptyHistoryText.Text = chatStrings.EmptyHistoryMessage;
        ThinkingSenderText.Text = assistantDisplayName;
        ThinkingText.Text = chatStrings.ThinkingMessage;
        QueueLimitNoticeText.Text = chatStrings.QueueFullNotice;
        ToolApprovalToolLabelText.Text = chatStrings.ToolApprovalToolLabel;
        ToolApprovalArgsLabelText.Text = chatStrings.ToolApprovalArgumentsLabel;
        ToolApprovalHintText.Text = chatStrings.ToolApprovalTimeoutHint;
        DenyToolButton.Content = chatStrings.ToolApprovalDenyButton;
        AllowOnceToolButton.Content = chatStrings.ToolApprovalAllowOnceButton;
        TaskApprovalSummaryLabelText.Text = chatStrings.TaskApprovalSummaryLabel;
        TaskApprovalWorkspaceLabelText.Text = chatStrings.TaskApprovalWorkspaceLabel;
        TaskApprovalAccessLabelText.Text = chatStrings.TaskApprovalAccessLabel;
        TaskApprovalAccessValueText.Text = chatStrings.TaskApprovalAccessReadOnly;
        TaskApprovalHintText.Text = chatStrings.TaskApprovalTimeoutHint;
        CancelTaskApprovalButton.Content = chatStrings.TaskApprovalCancelButton;
        StartTaskApprovalButton.Content = chatStrings.TaskApprovalStartButton;
        CancelTaskButton.Content = chatStrings.TaskCancelButton;
    }

    private void DiscardPendingDialogueQueue()
    {
        dialogueController?.DiscardQueue();
    }

    private void HandlePersonaChanged(string personaId)
    {
        if (string.IsNullOrWhiteSpace(personaId)) return;
        if (dialogueController is not null && dialogueController.TryDeferPersonaSwitch(personaId))
        {
            deferredSidePersonaId = null;
            return;
        }
        if (IsAnySideTurnBusy())
        {
            deferredSidePersonaId = personaId;
            return;
        }
        deferredSidePersonaId = null;
        SwitchUiPersona(personaId);
    }

    private void TryApplyDeferredSidePersonaSwitch()
    {
        if (deferredSidePersonaId is not string next || IsAnySideTurnBusy()) return;
        if (dialogueController is not null && dialogueController.IsWaitingForReply) return;
        deferredSidePersonaId = null;
        HandlePersonaChanged(next);
    }

    private void HandleDeferredPersonaSwitch(string nextPersonaId, bool appendedReplyForPreviousPersona)
    {
        if (appendedReplyForPreviousPersona)
            _ = Dispatcher.InvokeAsync(() => SwitchUiPersona(nextPersonaId), DispatcherPriority.Background);
        else
            SwitchUiPersona(nextPersonaId);
    }

    private void SwitchUiPersona(string personaId)
    {
        if (personaViewState is null || string.Equals(personaId, activePersonaId, StringComparison.Ordinal))
            return;

        ChatPersonaSnapshot snapshot = personaViewState.LoadPersona(personaId);
        ApplyPersonaSnapshot(snapshot, announceSwitch: true);
    }

    private void ApplyPersonaSnapshot(ChatPersonaSnapshot snapshot, bool announceSwitch)
    {
        bool personaChanged = !string.Equals(activePersonaId, snapshot.PersonaId, StringComparison.Ordinal);
        activePersonaId = snapshot.PersonaId;
        assistantDisplayName = snapshot.AssistantDisplayName;
        if (personaChanged) ReloadChatIndex();
        if (personaChanged || !personaLookApplied) { ApplyPersonaLook(activePersonaId); personaLookApplied = true; }
        ThinkingSenderText.Text = assistantDisplayName;

        dialogueController?.ApplyPersonaSnapshot(snapshot);

        if (announceSwitch && currentAgentStatus == AgentSessionStatus.Ready)
            AgentStatus.Text = chatStrings.FormatPersonaSwitched(assistantDisplayName);

        NotifyStatusChanged();
        if (characterIconApplied) RefreshCharacterIcon();
    }

    private void HandleModelGenerateCompleted(ModelError? error)
    {
        lastGenerationFailed = error is not null;
        NotifyStatusChanged();
    }

    private void ShowAgentStatus(AgentSessionStatus status)
    {
        AgentSessionStatus previous = currentAgentStatus;
        currentAgentStatus = status;
        AgentStatus.Text = isUsingTool && status == AgentSessionStatus.Ready
            ? chatStrings.StatusUsingTool
            : chatStrings.FormatAgentStatus(status);

        bool showLogPath = status is AgentSessionStatus.Failed or AgentSessionStatus.VersionMismatch;
        if (showLogPath)
        {
            AgentLogPathText.Text = chatStrings.FormatLogLocation(sessionLog.LogPath);
            AgentLogPathText.Visibility = Visibility.Visible;
        }
        else
        {
            AgentLogPathText.Text = string.Empty;
            AgentLogPathText.Visibility = Visibility.Collapsed;
        }

        string dotBrushKey = status switch
        {
            AgentSessionStatus.Ready => "ChatStatusReadyDotBrush",
            AgentSessionStatus.Starting or AgentSessionStatus.Reconnecting => "ChatStatusBusyDotBrush",
            AgentSessionStatus.Failed or AgentSessionStatus.VersionMismatch => "ChatStatusErrorDotBrush",
            _ => "ChatStatusStoppedDotBrush"
        };
        if (TryFindResource(dotBrushKey) is Brush dotBrush)
            AgentStatusDot.Fill = dotBrush;

        if (status != previous)
        {
            if (status == AgentSessionStatus.Reconnecting && !isAgentRestarting)
                RecordStatusError(settingsStrings.ErrorAgentDisconnected);
            else if (status == AgentSessionStatus.Failed)
                RecordStatusError(settingsStrings.ErrorAgentFailed);
            else if (status == AgentSessionStatus.VersionMismatch)
                RecordStatusError(settingsStrings.ErrorAgentVersionMismatch);
        }

        UpdateInputActionStates();
        NotifyStatusChanged();
    }

    private void ShowToolUsageStatus(bool usingTool)
    {
        isUsingTool = usingTool;
        if (currentAgentStatus == AgentSessionStatus.Ready)
        {
            AgentStatus.Text = usingTool
                ? chatStrings.StatusUsingTool
                : chatStrings.FormatAgentStatus(currentAgentStatus);
        }
        ThinkingText.Text = usingTool
            ? chatStrings.StatusUsingTool
            : chatStrings.ThinkingMessage;
    }

    private void ShowToolApprovalCard(McpToolApprovalRequest request)
    {
        activeApprovalRequestId = request.RequestId;
        ToolApprovalTitleText.Text = chatStrings.FormatToolApprovalTitle(request.PersonaDisplayName);
        ToolApprovalToolNameText.Text = request.ToolName;
        ToolApprovalArgsText.Text = string.IsNullOrWhiteSpace(request.ArgumentsDisplay)
            ? chatStrings.ToolApprovalArgumentsEmpty
            : request.ArgumentsDisplay;
        ToolApprovalCard.Visibility = Visibility.Visible;
    }

    private void HideToolApprovalCard(string requestId)
    {
        if (!string.Equals(activeApprovalRequestId, requestId, StringComparison.Ordinal))
            return;

        activeApprovalRequestId = null;
        ToolApprovalCard.Visibility = Visibility.Collapsed;
        ToolApprovalArgsText.Text = string.Empty;
    }

    private void AllowOnceTool_Click(object sender, RoutedEventArgs e)
    {
        string? requestId = activeApprovalRequestId;
        if (string.IsNullOrEmpty(requestId)) return;
        HideToolApprovalCard(requestId);
        mcpServerManager.ApprovalGate.CompleteApproval(requestId, allowed: true);
    }

    private void DenyTool_Click(object sender, RoutedEventArgs e)
    {
        string? requestId = activeApprovalRequestId;
        if (string.IsNullOrEmpty(requestId)) return;
        HideToolApprovalCard(requestId);
        mcpServerManager.ApprovalGate.CompleteApproval(requestId, allowed: false);
    }

    private void ShowTaskApprovalCard(AgentTaskApprovalCardRequest request)
    {
        activeTaskApprovalRequestId = request.RequestId;
        bool isSearch = string.Equals(request.Kind, TaskKinds.Search, StringComparison.Ordinal);
        if (isSearch)
        {
            string queryText = !string.IsNullOrWhiteSpace(request.Query) ? request.Query : request.Summary;
            TaskApprovalTitleText.Text = chatStrings.FormatSearchApprovalTitle(request.PersonaDisplayName);
            TaskApprovalAccessValueText.Text = chatStrings.TaskApprovalAccessWebSearch;
            TaskApprovalSummaryLabelText.Text = chatStrings.TaskApprovalSearchQueryLabel;
            TaskApprovalSummaryText.Text = chatStrings.FormatSearchApprovalQuery(queryText);
            TaskApprovalWorkspaceText.Text = string.Empty;
            TaskApprovalWorkspaceRow.Visibility = Visibility.Collapsed;
        }
        else
        {
            TaskApprovalTitleText.Text = chatStrings.FormatTaskApprovalTitle(request.PersonaDisplayName);
            TaskApprovalAccessValueText.Text = chatStrings.TaskApprovalAccessReadOnly;
            TaskApprovalSummaryLabelText.Text = chatStrings.TaskApprovalSummaryLabel;
            TaskApprovalSummaryText.Text = request.Summary;
            TaskApprovalWorkspaceText.Text = request.WorkspacePath;
            TaskApprovalWorkspaceRow.Visibility = Visibility.Visible;
        }
        TaskApprovalCard.Visibility = Visibility.Visible;
    }

    private void HideTaskApprovalCard(string requestId)
    {
        if (!string.Equals(activeTaskApprovalRequestId, requestId, StringComparison.Ordinal))
            return;

        activeTaskApprovalRequestId = null;
        TaskApprovalCard.Visibility = Visibility.Collapsed;
        TaskApprovalSummaryText.Text = string.Empty;
        TaskApprovalWorkspaceText.Text = string.Empty;
    }

    private void StartTaskApproval_Click(object sender, RoutedEventArgs e)
    {
        string? requestId = activeTaskApprovalRequestId;
        if (string.IsNullOrEmpty(requestId)) return;
        HideTaskApprovalCard(requestId);
        agentTaskManager.CompleteTaskApproval(requestId, approved: true);
    }

    private void CancelTaskApproval_Click(object sender, RoutedEventArgs e)
    {
        string? requestId = activeTaskApprovalRequestId;
        if (string.IsNullOrEmpty(requestId)) return;
        HideTaskApprovalCard(requestId);
        agentTaskManager.CompleteTaskApproval(requestId, approved: false);
    }

    private void CancelTask_Click(object sender, RoutedEventArgs e)
    {
        CancelTaskButton.IsEnabled = false;
        agentTaskManager.CancelActiveTask();
    }

    private void UpdateTaskStatusBar(AgentTaskStatusSnapshot snapshot)
    {
        StopTaskBarHideTimer();

        if (!snapshot.IsVisible)
        {
            StopTaskElapsedTimer();
            TaskStatusBar.Visibility = Visibility.Collapsed;
            return;
        }

        TaskStatusMessageText.Text = snapshot.Message;
        TaskStatusBar.Visibility = Visibility.Visible;

        if (snapshot.IsRunning)
        {
            activeTaskStartedAt = snapshot.StartedAt ?? DateTimeOffset.UtcNow;
            UpdateTaskElapsedText();
            StartTaskElapsedTimer();
            CancelTaskButton.IsEnabled = true;
            CancelTaskButton.Visibility = Visibility.Visible;
            if (TryFindResource("ChatThinkingProgressBrush") is Brush runningBrush)
                TaskStatusDot.Fill = runningBrush;
        }
        else
        {
            StopTaskElapsedTimer();
            if (snapshot.StartedAt.HasValue)
            {
                activeTaskStartedAt = snapshot.StartedAt;
                UpdateTaskElapsedText();
            }
            CancelTaskButton.Visibility = Visibility.Collapsed;
            string dotBrushKey = snapshot.FinalStatus == TaskFinishedStatus.Completed
                ? "ChatStatusReadyDotBrush"
                : snapshot.FinalStatus is TaskFinishedStatus.Cancelled or TaskFinishedStatus.Timeout
                    ? "ChatStatusBusyDotBrush"
                    : "ChatStatusErrorDotBrush";
            if (TryFindResource(dotBrushKey) is Brush doneBrush)
                TaskStatusDot.Fill = doneBrush;

            StartTaskBarHideTimer();
        }
    }

    private void StartTaskElapsedTimer()
    {
        if (taskElapsedTimer is null)
        {
            taskElapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            taskElapsedTimer.Tick += (_, _) => UpdateTaskElapsedText();
        }
        if (!taskElapsedTimer.IsEnabled)
            taskElapsedTimer.Start();
    }

    private void StopTaskElapsedTimer() => taskElapsedTimer?.Stop();

    private void UpdateTaskElapsedText()
    {
        if (!activeTaskStartedAt.HasValue)
        {
            TaskElapsedText.Text = string.Empty;
            return;
        }
        TaskElapsedText.Text = ChatStrings.FormatTaskElapsed(DateTimeOffset.UtcNow - activeTaskStartedAt.Value);
    }

    private void StartTaskBarHideTimer()
    {
        if (taskBarHideTimer is null)
        {
            taskBarHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            taskBarHideTimer.Tick += (_, _) =>
            {
                taskBarHideTimer.Stop();
                if (!agentTaskManager.IsTaskBusy)
                    TaskStatusBar.Visibility = Visibility.Collapsed;
            };
        }
        taskBarHideTimer.Stop();
        taskBarHideTimer.Start();
    }

    private void StopTaskBarHideTimer() => taskBarHideTimer?.Stop();

    private void StopTaskTimers()
    {
        taskElapsedTimer?.Stop();
        taskBarHideTimer?.Stop();
    }

    private void HandleTaskReportReceived(DialogueReplyPayload reply, string personaId)
    {
        dialogueController?.AppendAssistantMessage(reply.Text, reply.Emotion?.Dominant, personaId);
        if (string.Equals(personaId, activePersonaId, StringComparison.Ordinal))
            mascotBubble?.ShowReply(reply.Text);
    }

    private void ShowActionResult(ActionResultPayload result)
    {
        agentActionStatusText = settingsStrings.FormatIntentResult(result.Status, result.Reason, result.FurnitureId);
        NotifyDeveloperStateChanged();
    }

    async Task ISettingsHost.RestartAgentAsync()
    {
        if (isAgentRestarting) return;
        isAgentRestarting = true;
        HideErrorBanner();
        NotifyStatusChanged();
        try
        {
            await Task.Run(() => agentRuntime.Restart());
        }
        finally
        {
            isAgentRestarting = false;
            NotifyStatusChanged();
        }
    }

    private void DialogueInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            _ = SendDialogueAsync();
        }
    }

    private async void SendDialogue_Click(object sender, RoutedEventArgs e)
    {
        try { await SendDialogueAsync(); }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
        catch (Exception ex) { sessionLog.Append($"Send dialogue failed ({ex.GetType().Name})."); }
    }

    private async void RetryDialogue_Click(object sender, RoutedEventArgs e)
    {
        if (dialogueController is null || isClosed || lifetime.IsCancellationRequested) return;
        try
        {
            ChatSubmitOutcome outcome = await dialogueController.RetryAsync(
                DialogueInput.Text,
                ClearDialogueInput,
                TryRestoreFailedInputIfEmpty,
                lifetime.Token);
            if (outcome is ChatSubmitOutcome.Sent or ChatSubmitOutcome.Queued)
                FocusDialogueInputIfSafe();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
        catch (Exception ex) { sessionLog.Append($"Retry dialogue failed ({ex.GetType().Name})."); }
    }

    private async Task SendDialogueAsync()
    {
        if (dialogueController is null || isClosed || lifetime.IsCancellationRequested) return;
        idleSearchScheduler.RecordUserInput();
        ChatSubmitOutcome outcome = await dialogueController.SubmitAsync(
            DialogueInput.Text,
            ClearDialogueInput,
            TryRestoreFailedInputIfEmpty,
            lifetime.Token);
        if (outcome is ChatSubmitOutcome.Sent or ChatSubmitOutcome.Queued)
            FocusDialogueInputIfSafe();
    }

    private async Task<(DialogueReplyPayload Reply, string PersonaId)> SendDialogueRequestToAgentAsync(
        string text,
        CancellationToken cancellationToken)
    {
        using var turnCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        activeDialogueCts = turnCts;
        try
        {
            TimeSpan? dialogueTimeout = aiSettings is not null && aiSettings.TimeoutSeconds > 45
                ? TimeSpan.FromSeconds(aiSettings.TimeoutSeconds + 15)
                : null;
            return await agentRuntime.SendUserMessageWithPersonaAsync(
                text,
                cancellationToken: turnCts.Token,
                timeout: dialogueTimeout);
        }
        finally
        {
            if (ReferenceEquals(activeDialogueCts, turnCts))
                activeDialogueCts = null;
        }
    }

    private void HandleDialogueTurnStarted()
    {
        agentActionStatusText = string.Empty;
        NotifyDeveloperStateChanged();
    }

    private void ClearDialogueInput() => DialogueInput.Clear();

    private bool TryRestoreFailedInputIfEmpty(string failedText)
    {
        if (!string.IsNullOrWhiteSpace(DialogueInput.Text))
            return false;

        DialogueInput.Text = failedText;
        DialogueInput.CaretIndex = failedText.Length;
        return true;
    }

    private void FocusDialogueInputIfSafe()
    {
        if (IsActive &&
            ToolApprovalCard.Visibility != Visibility.Visible &&
            TaskApprovalCard.Visibility != Visibility.Visible)
        {
            DialogueInput.Focus();
        }
    }

    private void SyncDialogueUiState()
    {
        ThinkingBubble.Visibility = isWaitingForReply ? Visibility.Visible : Visibility.Collapsed;
        QueueLimitNoticeText.Visibility = dialogueController?.ShouldShowQueueFullNotice == true
            ? Visibility.Visible
            : Visibility.Collapsed;

        DialogueErrorPresentation? activeError = dialogueController?.ActiveError;
        if (activeError is not null)
            ShowErrorBannerVisual(activeError);
        else
            HideErrorBannerVisual();

        UpdateEmptyHistoryVisibility();
        UpdateInputActionStates();
    }

    private void ShowErrorBannerVisual(DialogueErrorPresentation presentation)
    {
        ErrorMessageText.Text = presentation.Message;
        if (string.IsNullOrEmpty(presentation.Code))
        {
            ErrorCodeText.Text = string.Empty;
            ErrorCodeText.Visibility = Visibility.Collapsed;
        }
        else
        {
            ErrorCodeText.Text = presentation.Code;
            ErrorCodeText.Visibility = Visibility.Visible;
        }

        RetryDialogueButton.Visibility = presentation.CanRetry ? Visibility.Visible : Visibility.Collapsed;
        ErrorBanner.Visibility = Visibility.Visible;
    }

    private void HideErrorBanner()
    {
        dialogueController?.ClearError();
        HideErrorBannerVisual();
    }

    private void HideErrorBannerVisual()
    {
        ErrorBanner.Visibility = Visibility.Collapsed;
        RetryDialogueButton.Visibility = Visibility.Collapsed;
        ErrorMessageText.Text = string.Empty;
        ErrorCodeText.Text = string.Empty;
        ErrorCodeText.Visibility = Visibility.Collapsed;
    }

    private void UpdateInputActionStates()
    {
        bool ready = currentAgentStatus == AgentSessionStatus.Ready;
        if (dialogueController is not null)
        {
            SendDialogueButton.IsEnabled = dialogueController.CanSend;
            RetryDialogueButton.IsEnabled = dialogueController.CanRetry;
            QueueLimitNoticeText.Visibility = dialogueController.ShouldShowQueueFullNotice
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        else
        {
            SendDialogueButton.IsEnabled = ready;
            RetryDialogueButton.IsEnabled = false;
            QueueLimitNoticeText.Visibility = Visibility.Collapsed;
        }
        SidePane.SyncState();
    }

    private void UpdateEmptyHistoryVisibility()
    {
        int count = dialogueController?.Messages.Count ?? 0;
        EmptyHistoryText.Visibility = count == 0 && !isWaitingForReply
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ScrollChatToBottom()
    {
        _ = Dispatcher.InvokeAsync(() => ChatScrollViewer.ScrollToEnd(), DispatcherPriority.Background);
    }
}
