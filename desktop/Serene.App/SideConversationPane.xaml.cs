#nullable enable
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Serene.Desktop;

public partial class SideConversationPane : UserControl
{
    private ChatTurnController? controller;
    private ChatStrings strings = ChatStrings.Default;
    private readonly Dictionary<string, string> draftsByConversationId = new(StringComparer.Ordinal);

    public SideConversationPane()
    {
        InitializeComponent();
    }

    public event Action? CloseRequested;

    internal CancellationToken Lifetime { get; set; }
    internal string? ConversationId { get; private set; }

    // Shows one side conversation. The controller keeps its state (waiting, queue) while the pane shows another.
    internal void Attach(ChatTurnController next, SideConversation conversation, string projectName, ChatStrings chatStrings)
    {
        Detach();
        controller = next;
        strings = chatStrings;
        ConversationId = conversation.Id;
        controller.StateChanged += Sync;
        controller.ScrollToBottomRequested += ScrollToBottom;
        MessagesList.ItemsSource = controller.Messages;

        TitleText.Text = conversation.Title;
        ProjectText.Text = projectName;
        QuoteCard.Visibility = string.IsNullOrWhiteSpace(conversation.Quote) ? Visibility.Collapsed : Visibility.Visible;
        QuoteText.Text = conversation.Quote ?? string.Empty;
        QuoteLabelText.Text = strings.SideConversationQuoteLabel;
        EmptyText.Text = strings.EmptyHistoryMessage;
        ThinkingText.Text = strings.ThinkingMessage;
        QueueNoticeText.Text = strings.QueueFullNotice;
        RetryButton.Content = strings.RetryButton;
        InputBox.Tag = strings.InputPlaceholder;
        InputBox.Text = draftsByConversationId.TryGetValue(conversation.Id, out string? savedDraft) ? savedDraft : string.Empty;
        InputBox.CaretIndex = InputBox.Text.Length;
        SetName(SendButton, strings.SendButton);
        SetName(ClosePaneButton, strings.CloseSideConversationButton);
        Sync();
        ScrollToBottom();
    }

    internal void Detach()
    {
        if (ConversationId is string prevId)
        {
            if (string.IsNullOrEmpty(InputBox.Text))
                draftsByConversationId.Remove(prevId);
            else
                draftsByConversationId[prevId] = InputBox.Text;
        }
        InputBox.Clear();
        if (controller is not null)
        {
            controller.StateChanged -= Sync;
            controller.ScrollToBottomRequested -= ScrollToBottom;
        }
        controller = null;
        ConversationId = null;
        MessagesList.ItemsSource = null;
    }

    internal void SyncState() => Sync();

    internal void FocusInput() => InputBox.Focus();

    private void Sync()
    {
        if (controller is null) return;
        ThinkingBubble.Visibility = controller.IsWaitingForReply ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = controller.Messages.Count == 0 && !controller.IsWaitingForReply ? Visibility.Visible : Visibility.Collapsed;
        QueueNoticeText.Visibility = controller.ShouldShowQueueFullNotice ? Visibility.Visible : Visibility.Collapsed;
        SendButton.IsEnabled = controller.CanSend;
        if (controller.ActiveError is { } error)
        {
            ErrorText.Text = error.Message;
            RetryButton.Visibility = error.CanRetry ? Visibility.Visible : Visibility.Collapsed;
            RetryButton.IsEnabled = controller.CanRetry;
            ErrorBanner.Visibility = Visibility.Visible;
        }
        else
        {
            ErrorBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void ScrollToBottom() =>
        _ = Dispatcher.InvokeAsync(() => HistoryScroll.ScrollToEnd(), DispatcherPriority.Background);

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        try { await SendAsync(); }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
    }

    private async void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Same as the big conversation: Enter sends, Shift+Enter is a new line (IME confirmation is not Key.Enter).
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        try { await SendAsync(); }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
    }

    private async Task SendAsync()
    {
        ChatTurnController? target = controller;
        string? targetConversationId = ConversationId;
        if (target is null || Lifetime.IsCancellationRequested) return;
        await target.SubmitAsync(
            InputBox.Text,
            () =>
            {
                if (ReferenceEquals(controller, target)) InputBox.Clear();
                if (targetConversationId is not null) draftsByConversationId.Remove(targetConversationId);
            },
            failedText => RestoreIfEmptyFor(target, targetConversationId, failedText),
            Lifetime);
    }

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        ChatTurnController? target = controller;
        string? targetConversationId = ConversationId;
        if (target is null || Lifetime.IsCancellationRequested) return;
        try
        {
            await target.RetryAsync(
                InputBox.Text,
                () =>
                {
                    if (ReferenceEquals(controller, target)) InputBox.Clear();
                    if (targetConversationId is not null) draftsByConversationId.Remove(targetConversationId);
                },
                failedText => RestoreIfEmptyFor(target, targetConversationId, failedText),
                Lifetime);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
    }

    private bool RestoreIfEmptyFor(ChatTurnController target, string? targetConversationId, string failedText)
    {
        if (!ReferenceEquals(controller, target))
        {
            if (targetConversationId is not null && !draftsByConversationId.ContainsKey(targetConversationId))
                draftsByConversationId[targetConversationId] = failedText;
            return false;
        }
        if (!string.IsNullOrWhiteSpace(InputBox.Text)) return false;
        InputBox.Text = failedText;
        InputBox.CaretIndex = failedText.Length;
        return true;
    }

    private void ClosePane_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private static void SetName(Button button, string name)
    {
        button.ToolTip = name;
        AutomationProperties.SetName(button, name);
    }
}
