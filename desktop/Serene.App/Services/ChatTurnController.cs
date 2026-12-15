#nullable enable
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using Serene.Shared.Contract;

namespace Serene.Desktop;

internal sealed class ChatDisplayMessage : INotifyPropertyChanged
{
    private bool isQueued;
    private string? queuedLabel;

    public bool IsUser { get; init; }
    public string Sender { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public string? EmotionLabel { get; init; }
    public bool HasEmotionLabel => !string.IsNullOrEmpty(EmotionLabel);

    public bool IsQueued
    {
        get => isQueued;
        set
        {
            if (isQueued == value) return;
            isQueued = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsQueued)));
        }
    }

    public string? QueuedLabel
    {
        get => queuedLabel;
        set
        {
            if (string.Equals(queuedLabel, value, StringComparison.Ordinal)) return;
            queuedLabel = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(QueuedLabel)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

internal enum ChatSubmitOutcome
{
    Ignored,
    AgentUnavailable,
    QueueFull,
    Queued,
    Sent
}

// UI-independent chat send/queue orchestrator (U5):
// - Sends only one dialogue.user_message to Agent at a time (contract & Agent Core unchanged).
// - Queues up to 5 user messages submitted while waiting for a reply (including during U4 tool approval),
//   displaying each immediately with the "送信待ち" badge.
// - On reply, combines all queued messages with '\n' into a single next dialogue.user_message and clears their badges.
// - On timeout/error/cancellation, keeps queued messages unsent with their badges; Retry sends the failed message
//   first and then drains the queued messages on success.
// - Discards queued messages on persona switch or shutdown.
internal sealed class ChatTurnController
{
    public const int MaxQueuedMessages = 5;

    private readonly Func<string, CancellationToken, Task<(DialogueReplyPayload Reply, string PersonaId)>> sendDialogueAsync;
    private readonly Func<bool> isAgentReady;
    private readonly Func<bool> hasPendingPersonaSwitch;
    private readonly Func<string?>? currentAgentPersonaId;
    // F2-3 (U-9): only one reply is awaited at a time across the big and side conversations. While another
    // conversation waits, messages here are queued and go out from SendQueuedAsync when that turn ends.
    private readonly Func<bool> isOtherTurnBusy;
    private readonly List<(string Text, ChatDisplayMessage Bubble)> queuedMessages = new();
    private ChatStrings strings;
    private string? pendingPersonaId;

    public ChatTurnController(
        Func<string, CancellationToken, Task<(DialogueReplyPayload Reply, string PersonaId)>> sendDialogueAsync,
        Func<bool> isAgentReady,
        Func<bool>? hasPendingPersonaSwitch = null,
        ChatStrings? strings = null,
        string initialPersonaId = PersonaStore.DefaultPersonaId,
        string? initialAssistantDisplayName = null,
        Func<string?>? currentAgentPersonaId = null,
        Func<bool>? isOtherTurnBusy = null)
    {
        this.isOtherTurnBusy = isOtherTurnBusy ?? (() => false);
        this.sendDialogueAsync = sendDialogueAsync ?? throw new ArgumentNullException(nameof(sendDialogueAsync));
        this.isAgentReady = isAgentReady ?? throw new ArgumentNullException(nameof(isAgentReady));
        this.hasPendingPersonaSwitch = hasPendingPersonaSwitch ?? (() => false);
        this.currentAgentPersonaId = currentAgentPersonaId;
        this.strings = strings ?? ChatStrings.Default;
        ActivePersonaId = string.IsNullOrWhiteSpace(initialPersonaId)
            ? PersonaStore.DefaultPersonaId
            : initialPersonaId;
        AssistantDisplayName = string.IsNullOrWhiteSpace(initialAssistantDisplayName)
            ? this.strings.SenderAssistant
            : initialAssistantDisplayName;
    }

    public ObservableCollection<ChatDisplayMessage> Messages { get; } = new();
    public int QueuedCount => queuedMessages.Count;
    public bool IsWaitingForReply { get; private set; }
    public bool IsQueueFull => queuedMessages.Count >= MaxQueuedMessages;
    public bool ShouldShowQueueFullNotice => IsBusy && IsQueueFull;
    public bool CanSend => isAgentReady() && !(IsBusy && IsQueueFull);
    private bool IsBusy => IsWaitingForReply || isOtherTurnBusy();
    public bool CanRetry => !IsWaitingForReply && isAgentReady() && ActiveError is { CanRetry: true };
    public DialogueErrorPresentation? ActiveError { get; private set; }
    public string? LastFailedInputText { get; private set; }
    public bool LastFailedTextRestoredToInput { get; private set; }
    public string ActivePersonaId { get; private set; }
    public string AssistantDisplayName { get; private set; }

    public event Action? StateChanged;
    public event Action? TurnStarted;
    public event Action? ScrollToBottomRequested;
    public event Action<DialogueErrorPresentation>? ErrorShown;
    public event Action<string, bool>? PersonaSwitchDeferred;
    // A reply for the persona on screen was added to Messages (read-aloud, V2). Not raised for replies that arrive
    // while the persona is switching, nor on failures or cancellation.
    public event Action<DialogueReplyPayload>? ReplyReceived;
    // A turn ended (reply, failure or cancellation): other conversations may send what they queued.
    public event Action? TurnFinished;

    public void UpdateStrings(ChatStrings nextStrings)
    {
        strings = nextStrings ?? ChatStrings.Default;
        foreach ((_, ChatDisplayMessage bubble) in queuedMessages)
        {
            bubble.QueuedLabel = strings.QueuedMessageBadge;
        }
        StateChanged?.Invoke();
    }

    public void ApplyPersonaSnapshot(ChatPersonaSnapshot snapshot)
    {
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));

        ActivePersonaId = snapshot.PersonaId;
        AssistantDisplayName = snapshot.AssistantDisplayName;
        pendingPersonaId = null;
        queuedMessages.Clear();
        LastFailedInputText = null;
        LastFailedTextRestoredToInput = false;

        Messages.Clear();
        foreach (ChatHistoryItem item in snapshot.Messages)
        {
            Messages.Add(new ChatDisplayMessage
            {
                IsUser = item.Role == ChatMessageRole.User,
                Sender = item.Role == ChatMessageRole.User ? strings.SenderUser : AssistantDisplayName,
                Text = item.Text,
                EmotionLabel = item.Role == ChatMessageRole.Assistant
                    ? strings.GetEmotionLabel(item.EmotionDominant)
                    : null
            });
        }

        StateChanged?.Invoke();
        if (Messages.Count > 0)
            ScrollToBottomRequested?.Invoke();
    }

    // Returns true when a dialogue turn is in flight and the UI persona switch must be deferred.
    // Queued messages for the previous persona are discarded immediately.
    public bool TryDeferPersonaSwitch(string personaId)
    {
        if (!IsWaitingForReply)
            return false;

        pendingPersonaId = personaId;
        DiscardQueue();
        return true;
    }

    public void DiscardQueue()
    {
        if (queuedMessages.Count == 0)
            return;

        foreach ((_, ChatDisplayMessage bubble) in queuedMessages)
        {
            Messages.Remove(bubble);
        }
        queuedMessages.Clear();
        StateChanged?.Invoke();
    }

    public void ClearError()
    {
        if (ActiveError is null)
            return;

        ActiveError = null;
        StateChanged?.Invoke();
    }

    // Appends an assistant-originated message (e.g. a background task report on task.finished, T1 §3).
    public void AppendAssistantMessage(string text, string? emotionDominant, string personaId)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!string.Equals(personaId, ActivePersonaId, StringComparison.Ordinal)) return;

        var bubble = new ChatDisplayMessage
        {
            IsUser = false,
            Sender = AssistantDisplayName,
            Text = text.Trim(),
            EmotionLabel = strings.GetEmotionLabel(emotionDominant)
        };
        InsertBeforeFirstQueuedBubble(bubble);
        StateChanged?.Invoke();
        ScrollToBottomRequested?.Invoke();
    }

    public Task<ChatSubmitOutcome> SubmitAsync(
        string? rawInput,
        Action clearInput,
        Func<string, bool> tryRestoreInputIfEmpty,
        CancellationToken cancellationToken = default)
    {
        string trimmed = (rawInput ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
            return Task.FromResult(ChatSubmitOutcome.Ignored);

        if (IsBusy)
        {
            if (!isAgentReady())
                return Task.FromResult(ChatSubmitOutcome.AgentUnavailable);

            if (queuedMessages.Count >= MaxQueuedMessages)
            {
                StateChanged?.Invoke();
                return Task.FromResult(ChatSubmitOutcome.QueueFull);
            }

            var queuedBubble = new ChatDisplayMessage
            {
                IsUser = true,
                Sender = strings.SenderUser,
                Text = trimmed,
                IsQueued = true,
                QueuedLabel = strings.QueuedMessageBadge
            };
            Messages.Add(queuedBubble);
            queuedMessages.Add((trimmed, queuedBubble));
            clearInput();
            StateChanged?.Invoke();
            ScrollToBottomRequested?.Invoke();
            return Task.FromResult(ChatSubmitOutcome.Queued);
        }

        if (!isAgentReady())
        {
            ShowError(DialogueErrorFormatter.ResolveAgentUnavailable(strings));
            return Task.FromResult(ChatSubmitOutcome.AgentUnavailable);
        }

        return SendInitialMessageAsync(trimmed, clearInput, tryRestoreInputIfEmpty, cancellationToken);
    }

    // Sends what was queued while another conversation was waiting (F2-3). Does nothing while any turn is in flight.
    public async Task SendQueuedAsync(CancellationToken cancellationToken = default)
    {
        if (IsWaitingForReply || queuedMessages.Count == 0 || isOtherTurnBusy() || !isAgentReady())
            return;

        List<(string Text, ChatDisplayMessage Bubble)> batch = queuedMessages.ToList();
        queuedMessages.Clear();
        foreach ((_, ChatDisplayMessage bubble) in batch)
            bubble.IsQueued = false;

        await RunTurnLoopAsync(
            string.Join("\n", batch.Select(item => item.Text)),
            batch.Select(item => item.Bubble).ToList(),
            _ => false,
            cancellationToken);
    }

    public Task<ChatSubmitOutcome> RetryAsync(
        string? currentInput,
        Action clearInput,
        Func<string, bool> tryRestoreInputIfEmpty,
        CancellationToken cancellationToken = default)
    {
        if (IsWaitingForReply)
            return Task.FromResult(ChatSubmitOutcome.Ignored);

        string trimmedInput = (currentInput ?? string.Empty).Trim();
        string textToSend;
        bool shouldClearInput;

        if (LastFailedTextRestoredToInput)
        {
            if (!string.IsNullOrEmpty(trimmedInput))
            {
                textToSend = trimmedInput;
                shouldClearInput = true;
            }
            else if (!string.IsNullOrWhiteSpace(LastFailedInputText))
            {
                textToSend = LastFailedInputText.Trim();
                shouldClearInput = false;
            }
            else
            {
                return Task.FromResult(ChatSubmitOutcome.Ignored);
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(LastFailedInputText))
            {
                textToSend = LastFailedInputText.Trim();
                shouldClearInput = false;
            }
            else if (!string.IsNullOrEmpty(trimmedInput))
            {
                textToSend = trimmedInput;
                shouldClearInput = true;
            }
            else
            {
                return Task.FromResult(ChatSubmitOutcome.Ignored);
            }
        }

        if (!isAgentReady())
        {
            ShowError(DialogueErrorFormatter.ResolveAgentUnavailable(strings));
            return Task.FromResult(ChatSubmitOutcome.AgentUnavailable);
        }

        return SendInitialMessageAsync(
            textToSend,
            shouldClearInput ? clearInput : () => { },
            tryRestoreInputIfEmpty,
            cancellationToken);
    }

    private async Task<ChatSubmitOutcome> SendInitialMessageAsync(
        string text,
        Action clearInput,
        Func<string, bool> tryRestoreInputIfEmpty,
        CancellationToken cancellationToken)
    {
        ActiveError = null;
        LastFailedInputText = null;
        LastFailedTextRestoredToInput = false;
        clearInput();

        var initialBubble = new ChatDisplayMessage
        {
            IsUser = true,
            Sender = strings.SenderUser,
            Text = text
        };
        InsertBeforeFirstQueuedBubble(initialBubble);

        await RunTurnLoopAsync(text, new List<ChatDisplayMessage> { initialBubble }, tryRestoreInputIfEmpty, cancellationToken);
        return ChatSubmitOutcome.Sent;
    }

    private async Task RunTurnLoopAsync(
        string initialText,
        List<ChatDisplayMessage> initialBubbles,
        Func<string, bool> tryRestoreInputIfEmpty,
        CancellationToken cancellationToken)
    {
        IsWaitingForReply = true;
        StateChanged?.Invoke();
        ScrollToBottomRequested?.Invoke();

        string currentText = initialText;
        List<ChatDisplayMessage> currentBubbles = initialBubbles;
        bool appendedReplyForPreviousPersona = false;

        try
        {
            while (true)
            {
                TurnStarted?.Invoke();
                string sentPersonaId = ActivePersonaId;
                string sentAssistantName = AssistantDisplayName;

                (DialogueReplyPayload reply, string replyPersonaId) =
                    await sendDialogueAsync(currentText, cancellationToken);

                if (string.Equals(replyPersonaId, sentPersonaId, StringComparison.Ordinal))
                {
                    Messages.Add(new ChatDisplayMessage
                    {
                        IsUser = false,
                        Sender = sentAssistantName,
                        Text = reply.Text,
                        EmotionLabel = strings.GetEmotionLabel(reply.Emotion?.Dominant)
                    });
                    appendedReplyForPreviousPersona = true;
                    ScrollToBottomRequested?.Invoke();
                    ReplyReceived?.Invoke(reply);
                }
                else
                {
                    // Sent while session.start was in flight: switch UI directly to the new persona's persisted history.
                    pendingPersonaId = replyPersonaId;
                }

                LastFailedInputText = null;
                LastFailedTextRestoredToInput = false;
                ActiveError = null;

                // The Agent-side switch (session.start) can finish before this continuation runs, which clears
                // hasPendingPersonaSwitch(); the Agent persona differing from the reply's persona covers that case.
                if (!string.IsNullOrEmpty(pendingPersonaId) ||
                    hasPendingPersonaSwitch() ||
                    AgentPersonaDiffersFrom(replyPersonaId))
                {
                    DiscardQueue();
                    break;
                }

                if (queuedMessages.Count == 0)
                    break;

                // Combine queued utterances with '\n' into a single next dialogue.user_message and remove their badges.
                List<(string Text, ChatDisplayMessage Bubble)> batch = queuedMessages.ToList();
                queuedMessages.Clear();

                var nextTexts = new List<string>(batch.Count);
                var nextBubbles = new List<ChatDisplayMessage>(batch.Count);
                foreach ((string queuedText, ChatDisplayMessage bubble) in batch)
                {
                    bubble.IsQueued = false;
                    nextTexts.Add(queuedText);
                    nextBubbles.Add(bubble);
                }

                currentText = string.Join("\n", nextTexts);
                currentBubbles = nextBubbles;
                appendedReplyForPreviousPersona = false;
                StateChanged?.Invoke();
                ScrollToBottomRequested?.Invoke();
            }
        }
        catch (TimeoutException)
        {
            RemoveBubbles(currentBubbles);
            HandleFailure(currentText, DialogueErrorFormatter.ResolveTimeout(strings), tryRestoreInputIfEmpty);
        }
        catch (OperationCanceledException)
        {
            RemoveBubbles(currentBubbles);
        }
        catch (ContractErrorException ex)
        {
            RemoveBubbles(currentBubbles);
            DialogueErrorPresentation? presentation = DialogueErrorFormatter.Resolve(ex.Error, strings);
            if (presentation is not null)
                HandleFailure(currentText, presentation, tryRestoreInputIfEmpty);
        }
        catch (InvalidOperationException)
        {
            RemoveBubbles(currentBubbles);
            DialogueErrorPresentation presentation = isAgentReady()
                ? DialogueErrorFormatter.ResolveSendFailure(strings)
                : DialogueErrorFormatter.ResolveAgentUnavailable(strings);
            HandleFailure(currentText, presentation, tryRestoreInputIfEmpty);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            RemoveBubbles(currentBubbles);
            HandleFailure(currentText, DialogueErrorFormatter.ResolveSendFailure(strings), tryRestoreInputIfEmpty);
        }
        finally
        {
            IsWaitingForReply = false;
            string? nextPersonaId = pendingPersonaId;
            pendingPersonaId = null;

            StateChanged?.Invoke();
            ScrollToBottomRequested?.Invoke();

            if (!string.IsNullOrEmpty(nextPersonaId) &&
                !string.Equals(nextPersonaId, ActivePersonaId, StringComparison.Ordinal))
            {
                PersonaSwitchDeferred?.Invoke(nextPersonaId, appendedReplyForPreviousPersona);
            }
            TurnFinished?.Invoke();
        }
    }

    private bool AgentPersonaDiffersFrom(string replyPersonaId)
    {
        string? agentPersonaId = currentAgentPersonaId?.Invoke();
        return !string.IsNullOrEmpty(agentPersonaId) &&
            !string.Equals(agentPersonaId, replyPersonaId, StringComparison.Ordinal);
    }

    private void InsertBeforeFirstQueuedBubble(ChatDisplayMessage bubble)
    {
        if (queuedMessages.Count > 0)
        {
            int firstQueuedIndex = Messages.IndexOf(queuedMessages[0].Bubble);
            if (firstQueuedIndex >= 0)
            {
                Messages.Insert(firstQueuedIndex, bubble);
                return;
            }
        }
        Messages.Add(bubble);
    }

    private void RemoveBubbles(IEnumerable<ChatDisplayMessage> bubbles)
    {
        foreach (ChatDisplayMessage bubble in bubbles)
        {
            Messages.Remove(bubble);
        }
    }

    private void HandleFailure(
        string failedText,
        DialogueErrorPresentation presentation,
        Func<string, bool> tryRestoreInputIfEmpty)
    {
        LastFailedInputText = failedText;
        LastFailedTextRestoredToInput = tryRestoreInputIfEmpty(failedText);
        ShowError(presentation);
    }

    private void ShowError(DialogueErrorPresentation presentation)
    {
        ActiveError = presentation;
        ErrorShown?.Invoke(presentation);
        StateChanged?.Invoke();
    }
}
