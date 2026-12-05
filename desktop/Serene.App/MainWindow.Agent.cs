#nullable enable
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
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
        ShowAgentStatus(AgentSessionStatus.Starting);
        agentRuntime.Start();
    }

    private void ApplyChatStrings()
    {
        SendDialogueButton.Content = chatStrings.SendButton;
        RetryDialogueButton.Content = chatStrings.RetryButton;
        RestartAgentButton.Content = chatStrings.RestartAgentButton;
        DeveloperExpander.Header = chatStrings.DeveloperSectionTitle;
        DialogueInput.Tag = chatStrings.InputPlaceholder;
        EmptyHistoryText.Text = chatStrings.EmptyHistoryMessage;
        ThinkingSenderText.Text = assistantDisplayName;
        ThinkingText.Text = chatStrings.ThinkingMessage;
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
    }

    private void ShowAgentStatus(AgentSessionStatus status)
    {
        currentAgentStatus = status;
        AgentStatus.Text = chatStrings.FormatAgentStatus(status);

        bool showRestart = status is AgentSessionStatus.Failed or AgentSessionStatus.VersionMismatch;
        RestartAgentButton.Visibility = showRestart ? Visibility.Visible : Visibility.Collapsed;

        if (showRestart)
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

        UpdateInputActionStates();
    }

    private void ShowActionResult(ActionResultPayload result)
    {
        string reason = string.IsNullOrEmpty(result.Reason) ? string.Empty : $" / {result.Reason}";
        string seat = string.IsNullOrEmpty(result.FurnitureId) ? string.Empty : $" ({result.FurnitureId})";
        AgentActionText.Text = $"Intent結果: {result.Status}{reason}{seat}";
    }

    private void RestartAgent_Click(object sender, RoutedEventArgs e)
    {
        HideErrorBanner();
        agentRuntime.Restart();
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

        AgentActionText.Text = string.Empty;
        string sentPersonaId = activePersonaId;
        string sentAssistantName = assistantDisplayName;
        bool appendedReplyForPreviousPersona = false;
        try
        {
            (DialogueReplyPayload reply, string replyPersonaId) =
                await agentRuntime.SendUserMessageWithPersonaAsync(text, cancellationToken: lifetime.Token);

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
