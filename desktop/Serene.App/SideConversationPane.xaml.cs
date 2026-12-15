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
        SetName(SendButton, strings.SendButton);
        SetName(ClosePaneButton, strings.CloseSideConversationButton);
        Sync();
        ScrollToBottom();
    }

    internal void Detach()
    {
        if (controller is not null)
        {
            controller.StateChanged -= Sync;
            controller.ScrollToBottomRequested -= ScrollToBottom;
        }
        controller = null;
        ConversationId = null;
        MessagesList.ItemsSource = null;
    }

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

    private async void Send_Click(object sender, RoutedEventArgs e) => await SendAsync();

    private async void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Same as the big conversation: Enter sends, Shift+Enter is a new line (IME confirmation is not Key.Enter).
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        await SendAsync();
    }

    private async Task SendAsync()
    {
        if (controller is null) return;
        await controller.SubmitAsync(InputBox.Text, () => InputBox.Clear(), RestoreIfEmpty, Lifetime);
    }

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (controller is null) return;
        await controller.RetryAsync(InputBox.Text, () => InputBox.Clear(), RestoreIfEmpty, Lifetime);
    }

    private bool RestoreIfEmpty(string failedText)
    {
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
