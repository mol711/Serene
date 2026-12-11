#nullable enable
using System.Collections.Specialized;

namespace Serene.Desktop;

// Mascot mode on the app side: the speech bubble that shows replies next to the character.
public partial class MainWindow
{
    private MascotBubbleController? mascotBubble;

    private void StartMascotBubble(ChatTurnController controller)
    {
        mascotBubble = new MascotBubbleController(
            () => renderer.MainWindowHandle,
            () => chatStrings.ThinkingMessage);
        controller.TurnStarted += mascotBubble.ShowThinking;
        controller.Messages.CollectionChanged += (_, e) =>
        {
            // Only replies of a turn in progress; restoring the history also adds messages.
            if (e.Action != NotifyCollectionChangedAction.Add || e.NewItems is null || !controller.IsWaitingForReply) return;
            foreach (object item in e.NewItems)
                if (item is ChatDisplayMessage { IsUser: false } reply)
                    mascotBubble.ShowReply(reply.Text);
        };
        controller.StateChanged += () =>
        {
            // A failed or cancelled turn ends without a reply: drop the "thinking" bubble.
            if (!controller.IsWaitingForReply) mascotBubble.EndThinking();
        };
    }
}

internal sealed class MascotBubbleController
{
    private readonly Func<IntPtr> mascotWindow;
    private readonly Func<string> thinkingText;
    private MascotBubbleWindow? window;
    private bool mascotRunning;
    private bool thinking;

    public MascotBubbleController(Func<IntPtr> mascotWindow, Func<string> thinkingText)
    {
        this.mascotWindow = mascotWindow;
        this.thinkingText = thinkingText;
    }

    public void SetMascotRunning(bool running)
    {
        mascotRunning = running;
        if (!running) window?.HideBubble();
    }

    public void ShowThinking()
    {
        if (!mascotRunning) return;
        thinking = true;
        Window().ShowText(thinkingText(), duration: null);
    }

    public void EndThinking()
    {
        if (!thinking) return;
        thinking = false;
        window?.HideBubble();
    }

    public void ShowReply(string text)
    {
        thinking = false;
        if (!mascotRunning || string.IsNullOrWhiteSpace(text)) return;
        Window().ShowText(text.Trim(), MascotBubblePlacement.DisplayDuration(text));
    }

    private MascotBubbleWindow Window() => window ??= new MascotBubbleWindow(mascotWindow);
}
