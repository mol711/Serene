#nullable enable
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Serene.Shared.Contract;

namespace Serene.Desktop;

internal sealed class ChatDisplayMessage
{
    public bool IsUser { get; init; }
    public string Sender { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public string? EmotionLabel { get; init; }
    public bool HasEmotionLabel => !string.IsNullOrEmpty(EmotionLabel);
}

// Chat UI view orchestration (A7): loads Strings/Chat.ja.json, displays history copy (§5.4),
// shows waiting state, maps §5.6 errors with retry availability, and reflects §8 Agent lifecycle.
public partial class MainWindow
{
    private readonly ObservableCollection<ChatDisplayMessage> chatMessages = new();
    private ChatStrings chatStrings = ChatStrings.Default;
    private ChatPersonaViewState? personaViewState;
    private string assistantDisplayName = ChatStrings.Default.SenderAssistant;
    private string? pendingUiPersonaId;
    private AgentSessionStatus currentAgentStatus = AgentSessionStatus.Starting;
    private bool isWaitingForReply;
    private bool isUsingTool;
    private string? activeApprovalRequestId;
    private CancellationTokenSource? activeDialogueCts;
    private bool errorBannerAllowsRetry;
    private string? lastFailedInputText;

    private void StartAgentIntegration()
    {
        chatStrings = ChatStrings.LoadDefault(log: message => sessionLog.Append("ChatStrings " + message));
        personaViewState = new ChatPersonaViewState(
            personaStore,
            chatStrings,
            log: message => sessionLog.Append("PersonaStore " + message));

        ChatMessagesList.ItemsSource = chatMessages;
        ApplyChatStrings();
        ApplyPersonaSnapshot(personaViewState.LoadPersona(activePersonaId), announceSwitch: false);

        agentRuntime.StatusChanged += status => Dispatcher.InvokeAsync(() => ShowAgentStatus(status));
        agentCoordinator.ActionResultSent += result => Dispatcher.InvokeAsync(() => ShowActionResult(result));
        agentCoordinator.PersonaChanged += personaId => Dispatcher.InvokeAsync(() => HandlePersonaChanged(personaId));
        agentCoordinator.ModelGenerateCompleted += error => Dispatcher.InvokeAsync(() => HandleModelGenerateCompleted(error));
        agentCoordinator.ToolUsageChanged += usingTool => Dispatcher.InvokeAsync(() => ShowToolUsageStatus(usingTool));
        mcpServerManager.ApprovalGate.ApprovalRequested += req => Dispatcher.InvokeAsync(() => ShowToolApprovalCard(req));
        mcpServerManager.ApprovalGate.ApprovalClosed += requestId => Dispatcher.InvokeAsync(() => HideToolApprovalCard(requestId));
        ShowAgentStatus(AgentSessionStatus.Starting);
        agentRuntime.Start();
    }

    private void ApplyChatStrings()
    {
        SendDialogueButton.Content = chatStrings.SendButton;
        RetryDialogueButton.Content = chatStrings.RetryButton;
        OpenSettingsButton.ToolTip = chatStrings.OpenSettingsButton;
        AutomationProperties.SetName(OpenSettingsButton, chatStrings.OpenSettingsButton);
        DialogueInput.Tag = chatStrings.InputPlaceholder;
        EmptyHistoryText.Text = chatStrings.EmptyHistoryMessage;
        ThinkingSenderText.Text = assistantDisplayName;
        ThinkingText.Text = chatStrings.ThinkingMessage;
        ToolApprovalToolLabelText.Text = chatStrings.ToolApprovalToolLabel;
        ToolApprovalArgsLabelText.Text = chatStrings.ToolApprovalArgumentsLabel;
        ToolApprovalHintText.Text = chatStrings.ToolApprovalTimeoutHint;
        DenyToolButton.Content = chatStrings.ToolApprovalDenyButton;
        AllowOnceToolButton.Content = chatStrings.ToolApprovalAllowOnceButton;
    }

    private void HandlePersonaChanged(string personaId)
    {
        if (string.IsNullOrWhiteSpace(personaId)) return;
        if (isWaitingForReply)
        {
            pendingUiPersonaId = personaId;
            return;
        }
        SwitchUiPersona(personaId);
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
        activePersonaId = snapshot.PersonaId;
        assistantDisplayName = snapshot.AssistantDisplayName;
        ThinkingSenderText.Text = assistantDisplayName;

        chatMessages.Clear();
        foreach (ChatHistoryItem item in snapshot.Messages)
        {
            chatMessages.Add(new ChatDisplayMessage
            {
                IsUser = item.Role == ChatMessageRole.User,
                Sender = item.Role == ChatMessageRole.User ? chatStrings.SenderUser : assistantDisplayName,
                Text = item.Text,
                EmotionLabel = item.Role == ChatMessageRole.Assistant
                    ? chatStrings.GetEmotionLabel(item.EmotionDominant)
                    : null
            });
        }
        UpdateEmptyHistoryVisibility();
        if (chatMessages.Count > 0)
            ScrollChatToBottom();

        if (announceSwitch && currentAgentStatus == AgentSessionStatus.Ready)
            AgentStatus.Text = chatStrings.FormatPersonaSwitched(assistantDisplayName);

        NotifyStatusChanged();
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

    private async void SendDialogue_Click(object sender, RoutedEventArgs e) => await SendDialogueAsync();

    private async void RetryDialogue_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(DialogueInput.Text) && !string.IsNullOrWhiteSpace(lastFailedInputText))
            DialogueInput.Text = lastFailedInputText;
        await SendDialogueAsync();
    }

    private async Task SendDialogueAsync()
    {
        if (isWaitingForReply) return;

        string text = DialogueInput.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        if (currentAgentStatus != AgentSessionStatus.Ready)
        {
            ShowErrorBanner(DialogueErrorFormatter.ResolveAgentUnavailable(chatStrings));
            return;
        }

        HideErrorBanner();
        isWaitingForReply = true;
        DialogueInput.IsReadOnly = true;
        UpdateInputActionStates();

        var pendingUserBubble = new ChatDisplayMessage
        {
            IsUser = true,
            Sender = chatStrings.SenderUser,
            Text = text
        };
        chatMessages.Add(pendingUserBubble);
        ThinkingBubble.Visibility = Visibility.Visible;
        UpdateEmptyHistoryVisibility();
        ScrollChatToBottom();

        agentActionStatusText = string.Empty;
        NotifyDeveloperStateChanged();
        string sentPersonaId = activePersonaId;
        string sentAssistantName = assistantDisplayName;
        bool appendedReplyForPreviousPersona = false;
        using var turnCts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        activeDialogueCts = turnCts;
        try
        {
            TimeSpan? dialogueTimeout = aiSettings is not null && aiSettings.TimeoutSeconds > 45
                ? TimeSpan.FromSeconds(aiSettings.TimeoutSeconds + 15)
                : null;
            (DialogueReplyPayload reply, string replyPersonaId) =
                await agentRuntime.SendUserMessageWithPersonaAsync(text, cancellationToken: turnCts.Token, timeout: dialogueTimeout);

            if (string.Equals(replyPersonaId, sentPersonaId, StringComparison.Ordinal))
            {
                chatMessages.Add(new ChatDisplayMessage
                {
                    IsUser = false,
                    Sender = sentAssistantName,
                    Text = reply.Text,
                    EmotionLabel = chatStrings.GetEmotionLabel(reply.Emotion?.Dominant)
                });
                appendedReplyForPreviousPersona = true;
            }
            else
            {
                // Sent while session.start was in flight: switch UI directly to the new persona's persisted history.
                pendingUiPersonaId = replyPersonaId;
            }

            // Clear input only on success; preserve text on failure so the user can edit or retry (§7.2, §8).
            lastFailedInputText = null;
            DialogueInput.Clear();
            HideErrorBanner();
        }
        catch (TimeoutException)
        {
            chatMessages.Remove(pendingUserBubble);
            lastFailedInputText = text;
            ShowErrorBanner(DialogueErrorFormatter.ResolveTimeout(chatStrings));
        }
        catch (OperationCanceledException)
        {
            chatMessages.Remove(pendingUserBubble);
        }
        catch (ContractErrorException ex)
        {
            chatMessages.Remove(pendingUserBubble);
            DialogueErrorPresentation? presentation = DialogueErrorFormatter.Resolve(ex.Error, chatStrings);
            if (presentation is not null)
            {
                lastFailedInputText = text;
                ShowErrorBanner(presentation);
            }
        }
        catch (InvalidOperationException)
        {
            chatMessages.Remove(pendingUserBubble);
            lastFailedInputText = text;
            DialogueErrorPresentation presentation = currentAgentStatus == AgentSessionStatus.Ready
                ? DialogueErrorFormatter.ResolveSendFailure(chatStrings)
                : DialogueErrorFormatter.ResolveAgentUnavailable(chatStrings);
            ShowErrorBanner(presentation);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            chatMessages.Remove(pendingUserBubble);
            lastFailedInputText = text;
            ShowErrorBanner(DialogueErrorFormatter.ResolveSendFailure(chatStrings));
        }
        finally
        {
            if (ReferenceEquals(activeDialogueCts, turnCts))
                activeDialogueCts = null;
            ThinkingBubble.Visibility = Visibility.Collapsed;
            isWaitingForReply = false;
            DialogueInput.IsReadOnly = false;
            UpdateEmptyHistoryVisibility();
            UpdateInputActionStates();
            ScrollChatToBottom();
            if (!string.IsNullOrEmpty(pendingUiPersonaId))
            {
                string nextPersonaId = pendingUiPersonaId;
                pendingUiPersonaId = null;
                if (!string.Equals(nextPersonaId, activePersonaId, StringComparison.Ordinal))
                {
                    if (appendedReplyForPreviousPersona)
                        _ = Dispatcher.InvokeAsync(() => SwitchUiPersona(nextPersonaId), DispatcherPriority.Background);
                    else
                        SwitchUiPersona(nextPersonaId);
                }
            }
            if (IsActive)
                DialogueInput.Focus();
        }
    }

    private void ShowErrorBanner(DialogueErrorPresentation presentation)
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

        errorBannerAllowsRetry = presentation.CanRetry;
        RetryDialogueButton.Visibility = presentation.CanRetry ? Visibility.Visible : Visibility.Collapsed;
        ErrorBanner.Visibility = Visibility.Visible;
        RecordStatusError(presentation.Message);
        UpdateInputActionStates();
    }

    private void HideErrorBanner()
    {
        errorBannerAllowsRetry = false;
        ErrorBanner.Visibility = Visibility.Collapsed;
        RetryDialogueButton.Visibility = Visibility.Collapsed;
        ErrorMessageText.Text = string.Empty;
        ErrorCodeText.Text = string.Empty;
        ErrorCodeText.Visibility = Visibility.Collapsed;
    }

    private void UpdateInputActionStates()
    {
        bool canSendNow = !isWaitingForReply && currentAgentStatus == AgentSessionStatus.Ready;
        SendDialogueButton.IsEnabled = canSendNow;
        RetryDialogueButton.IsEnabled = canSendNow && errorBannerAllowsRetry;
    }

    private void UpdateEmptyHistoryVisibility()
    {
        EmptyHistoryText.Visibility = chatMessages.Count == 0 && !isWaitingForReply
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ScrollChatToBottom()
    {
        _ = Dispatcher.InvokeAsync(() => ChatScrollViewer.ScrollToEnd(), DispatcherPriority.Background);
    }
}
