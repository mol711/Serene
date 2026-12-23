#nullable enable
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Serene.Shared.Contract;

namespace Serene.Desktop;

// F2-3 (2026-12-15): side conversations. The sidebar lists them by project under the big conversation;
// a message's context menu branches a new one that quotes it (U-8). A side conversation sends with its own
// conversationId ("side-..."), so Agent Core keeps its history apart from "main". Only one reply is awaited
// at a time across all conversations (U-9): each ChatTurnController queues while another one waits.
public partial class MainWindow
{
    private ChatIndexStore? chatIndexStore;
    private ChatIndex chatIndex = new();
    private readonly Dictionary<string, ChatTurnController> sideControllers = new(StringComparer.Ordinal);
    private readonly List<(ChatTurnController Controller, Action TurnFinished, Action StateChanged, Action<DialogueErrorPresentation> ErrorShown)> sideSubscriptions = new();
    private SideConversation? openSideConversation;
    private bool suppressSidebarSelection;

    private void InitializeSideChats()
    {
        chatIndexStore = new ChatIndexStore(options.SettingsDirectory);
        SidePane.Lifetime = lifetime.Token;
        SidePane.CloseRequested += CloseSideConversation;
        CommandBindings.Add(new CommandBinding(SereneCommands.BranchFromMessage, BranchFromMessage_Executed, BranchFromMessage_CanExecute));
        dialogueController!.TurnFinished += () => DrainQueuedConversations(except: null);
        ReloadChatIndex();
    }

    private void ApplySideChatStrings()
    {
        SereneCommands.BranchFromMessage.Text = chatStrings.BranchFromMessage;
        ProjectsHeadingText.Text = chatStrings.ProjectsHeading;
        NewSideConversationButton.ToolTip = chatStrings.NewSideConversationButton;
        System.Windows.Automation.AutomationProperties.SetName(NewSideConversationButton, chatStrings.NewSideConversationButton);
        BackToMainButton.ToolTip = chatStrings.BackToMainButton;
        System.Windows.Automation.AutomationProperties.SetName(BackToMainButton, chatStrings.BackToMainButton);
    }

    private bool IsAnySideTurnBusy() => sideControllers.Values.Any(c => c.IsWaitingForReply);

    private bool IsAnyTurnBusy(ChatTurnController self) =>
        (!ReferenceEquals(self, dialogueController) && dialogueController?.IsWaitingForReply == true) ||
        sideControllers.Values.Any(c => !ReferenceEquals(c, self) && c.IsWaitingForReply);

    // A turn ended somewhere: the first conversation with queued messages sends them (one at a time).
    private void DrainQueuedConversations(ChatTurnController? except)
    {
        if (isClosed || lifetime.IsCancellationRequested) return;
        _ = Dispatcher.InvokeAsync(async () =>
        {
            if (isClosed || lifetime.IsCancellationRequested) return;
            try
            {
                IEnumerable<ChatTurnController> candidates = new[] { dialogueController! }.Concat(sideControllers.Values);
                foreach (ChatTurnController candidate in candidates)
                {
                    if (ReferenceEquals(candidate, except) || candidate.QueuedCount == 0) continue;
                    await candidate.SendQueuedAsync(lifetime.Token);
                    return;
                }
                TryApplyDeferredSidePersonaSwitch();
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                sessionLog.Append($"Queued conversation drain failed ({ex.GetType().Name}).");
            }
        }, DispatcherPriority.Background);
    }

    private void DiscardSideConversationQueues()
    {
        foreach (ChatTurnController controller in sideControllers.Values)
            controller.DiscardQueue();
    }

    // Persona changed (or startup): side conversations belong to a persona, so the list and the open pane follow it.
    private void ReloadChatIndex()
    {
        if (chatIndexStore is null) return;
        foreach (var sub in sideSubscriptions)
        {
            sub.Controller.TurnFinished -= sub.TurnFinished;
            sub.Controller.StateChanged -= sub.StateChanged;
            sub.Controller.ErrorShown -= sub.ErrorShown;
        }
        sideSubscriptions.Clear();
        foreach (ChatTurnController controller in sideControllers.Values) controller.DiscardQueue();
        sideControllers.Clear();
        CloseSideConversation();
        chatIndex = chatIndexStore.Load(activePersonaId, message => sessionLog.Append("Chats " + message));
        RebuildSideConversationList();
    }

    private void RebuildSideConversationList()
    {
        suppressSidebarSelection = true;
        try
        {
            SideConversationList.Items.Clear();
            foreach (ChatProject project in chatIndex.Projects)
            {
                SideConversationList.Items.Add(new ListBoxItem
                {
                    Content = SidebarRow("IconFolderStroke", project.Name, muted: true),
                    Focusable = false,
                    IsHitTestVisible = false,
                    Margin = new Thickness(0, 6, 0, 0)
                });
                foreach (SideConversation conversation in chatIndex.ConversationsIn(project.Id))
                {
                    var item = new ListBoxItem
                    {
                        Content = SidebarRow("IconConversationStroke", conversation.Title, muted: false),
                        Tag = conversation.Id,
                        Padding = new Thickness(26, 6, 10, 6),
                        ToolTip = conversation.Title
                    };
                    SideConversationList.Items.Add(item);
                    if (openSideConversation?.Id == conversation.Id) item.IsSelected = true;
                }
            }
        }
        finally { suppressSidebarSelection = false; }
    }

    private FrameworkElement SidebarRow(string iconKey, string text, bool muted)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new ContentControl
        {
            Style = (Style)FindResource("SereneIconStyle"),
            Content = FindResource(iconKey),
            Width = 14,
            Height = 14,
            Margin = new Thickness(0, 0, 8, 0),
            Foreground = muted ? (System.Windows.Media.Brush)FindResource("SereneSidebarMutedTextBrush") : (System.Windows.Media.Brush)FindResource("SereneGoldBrush")
        });
        row.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = muted ? 12 : 13,
            Foreground = muted ? (System.Windows.Media.Brush)FindResource("SereneSidebarMutedTextBrush") : (System.Windows.Media.Brush)FindResource("SereneSidebarTextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 170,
            VerticalAlignment = VerticalAlignment.Center
        });
        return row;
    }

    private void SideConversationList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressSidebarSelection) return;
        if (SideConversationList.SelectedItem is ListBoxItem { Tag: string id } &&
            chatIndex.FindConversation(id) is { } conversation)
        {
            OpenSideConversation(conversation);
        }
    }

    private void NewSideConversation_Click(object sender, RoutedEventArgs e) => CreateSideConversation(quote: null);

    private void BranchFromMessage_CanExecute(object sender, CanExecuteRoutedEventArgs e) =>
        e.CanExecute = e.Parameter is ChatDisplayMessage { Text.Length: > 0 } && chatIndexStore is not null;

    private void BranchFromMessage_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Parameter is ChatDisplayMessage message) CreateSideConversation(message.Text);
    }

    private void CreateSideConversation(string? quote)
    {
        if (chatIndexStore is null) return;
        var dialog = new NewConversationDialog(
            chatIndex.Projects.Select(p => p.Name),
            chatStrings.DefaultProjectName,
            quote,
            chatStrings) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        ChatProject project = chatIndex.GetOrAddProject(dialog.ProjectName);
        SideConversation conversation = chatIndex.AddConversation(
            project.Id, dialog.ConversationTitle, quote, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        SaveChatIndex();
        RebuildSideConversationList();
        OpenSideConversation(conversation);
    }

    private void SaveChatIndex()
    {
        try { chatIndexStore?.Save(activePersonaId, chatIndex); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sessionLog.Append($"Could not save {ChatIndexStore.FileName} ({ex.GetType().Name}).");
            RecordStatusError(ex.Message);
        }
    }

    private void OpenSideConversation(SideConversation conversation)
    {
        if (!sideControllers.TryGetValue(conversation.Id, out ChatTurnController? controller))
        {
            string conversationId = conversation.Id;
            controller = null!;
            ChatTurnController created = new ChatTurnController(
                sendDialogueAsync: (text, ct) => SendSideDialogueAsync(conversationId, text, ct),
                isAgentReady: () => currentAgentStatus == AgentSessionStatus.Ready,
                hasPendingPersonaSwitch: () => agentCoordinator.HasPendingPersonaSwitch,
                strings: chatStrings,
                initialPersonaId: activePersonaId,
                initialAssistantDisplayName: assistantDisplayName,
                currentAgentPersonaId: () => agentCoordinator.CurrentPersonaId,
                isOtherTurnBusy: () => IsAnyTurnBusy(controller));
            controller = created;
            var viewState = new ChatPersonaViewState(personaStore, chatStrings, conversationId: conversationId,
                log: message => sessionLog.Append("PersonaStore " + message));
            created.ApplyPersonaSnapshot(viewState.LoadPersona(activePersonaId));
            Action onTurnFinished = () => DrainQueuedConversations(except: null);
            Action onStateChanged = UpdateInputActionStates;
            Action<DialogueErrorPresentation> onErrorShown = presentation => RecordStatusError(presentation.Message);
            created.TurnFinished += onTurnFinished;
            created.StateChanged += onStateChanged;
            created.ErrorShown += onErrorShown;
            sideSubscriptions.Add((created, onTurnFinished, onStateChanged, onErrorShown));
            sideControllers[conversationId] = created;
        }

        openSideConversation = conversation;
        string projectName = chatIndex.FindProject(conversation.ProjectId)?.Name ?? string.Empty;
        SidePane.Attach(controller, conversation, projectName, chatStrings);
        suppressSidebarSelection = true;
        MainConversationItem.IsSelected = false;
        foreach (ListBoxItem item in SideConversationList.Items.OfType<ListBoxItem>())
            item.IsSelected = item.Tag as string == conversation.Id;
        suppressSidebarSelection = false;
        UpdateConversationLayout();
        SidePane.FocusInput();
    }

    // The first message of a branched conversation carries the quote, once (U-8).
    private async Task<(DialogueReplyPayload Reply, string PersonaId)> SendSideDialogueAsync(
        string conversationId, string text, CancellationToken cancellationToken)
    {
        string toSend = text;
        SideConversation? conversation = chatIndex.FindConversation(conversationId);
        if (conversation is { QuoteSent: false, Quote: { Length: > 0 } quote })
            toSend = $"{chatStrings.SideConversationQuotePrefix}\n> {quote.Replace("\n", "\n> ")}\n\n{text}";

        TimeSpan? dialogueTimeout = aiSettings is not null && aiSettings.TimeoutSeconds > 45
            ? TimeSpan.FromSeconds(aiSettings.TimeoutSeconds + 15)
            : null;
        (DialogueReplyPayload Reply, string PersonaId) result = await agentRuntime.SendUserMessageWithPersonaAsync(
            toSend, conversationId: conversationId, cancellationToken: cancellationToken, timeout: dialogueTimeout);

        if (conversation is { QuoteSent: false, Quote: { Length: > 0 } } && chatIndex.FindConversation(conversationId) is not null)
        {
            chatIndex.MarkQuoteSent(conversationId);
            SaveChatIndex();
        }
        return result;
    }

    private void CloseSideConversation()
    {
        openSideConversation = null;
        SidePane.Detach();
        suppressSidebarSelection = true;
        SideConversationList.SelectedItem = null;
        MainConversationItem.IsSelected = true;
        suppressSidebarSelection = false;
        UpdateConversationLayout();
    }

    private void BackToMain_Click(object sender, RoutedEventArgs e) => CloseSideConversation();

    private void PanesGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) UpdateConversationLayout();
    }

    // U-2 / U-11: side by side when both columns get 420 or more; otherwise the side conversation takes the area.
    private void UpdateConversationLayout()
    {
        if (openSideConversation is null)
        {
            MainPane.Visibility = Visibility.Visible;
            MainPaneColumn.Width = new GridLength(1, GridUnitType.Star);
            SidePane.Visibility = Visibility.Collapsed;
            SidePaneColumn.Width = new GridLength(0);
            BackToMainButton.Visibility = Visibility.Collapsed;
            ConversationTitleText.Text = chatStrings.MainConversationTitle;
            return;
        }

        bool sideBySide = ChatLayoutPolicy.CanShowSideBySide(PanesGrid.ActualWidth);
        SidePane.Visibility = Visibility.Visible;
        SidePaneColumn.Width = new GridLength(1, GridUnitType.Star);
        SidePane.PaneBorder.BorderThickness = sideBySide ? new Thickness(1, 0, 0, 0) : new Thickness(0);
        MainPane.Visibility = sideBySide ? Visibility.Visible : Visibility.Collapsed;
        MainPaneColumn.Width = sideBySide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        BackToMainButton.Visibility = sideBySide ? Visibility.Collapsed : Visibility.Visible;
        ConversationTitleText.Text = sideBySide ? chatStrings.MainConversationTitle : openSideConversation.Title;
    }
}
