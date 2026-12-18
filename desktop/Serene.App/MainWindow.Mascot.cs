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
            () => renderer.ShownWindowHandle,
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
    // Until when a line of Say is shown (UTC); a later reply or EndSay ends it.
    private DateTime sayingUntil;

    public MascotBubbleController(Func<IntPtr> mascotWindow, Func<string> thinkingText)
    {
        this.mascotWindow = mascotWindow;
        this.thinkingText = thinkingText;
    }

    public void SetMascotRunning(bool running)
    {
        mascotRunning = running;
        // A line of the character (Say) stays across a switch between the room, the wallpaper and the mascot.
        if (!running && !IsSaying) window?.HideBubble();
    }

    // A line the character says by itself (greeting, "じゃあね", the timers), in every display mode while the 3D runs.
    // The bubble is topmost only in mascot mode. AI replies keep to the mascot (ShowReply).
    public void Say(string text, TimeSpan? duration = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        thinking = false;
        TimeSpan shown = duration ?? MascotBubblePlacement.DisplayDuration(text);
        Window().ShowText(text.Trim(), shown, topmost: mascotRunning);
        sayingUntil = DateTime.UtcNow + shown;
    }

    public void EndSay()
    {
        if (!IsSaying) return;
        sayingUntil = default;
        window?.HideBubble();
    }

    public bool IsSaying => DateTime.UtcNow < sayingUntil;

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
        sayingUntil = default;
        if (!mascotRunning || string.IsNullOrWhiteSpace(text)) return;
        Window().ShowText(text.Trim(), MascotBubblePlacement.DisplayDuration(text));
    }

    public void Close()
    {
        thinking = false;
        sayingUntil = default;
        if (window is not null)
        {
            MascotBubbleWindow toClose = window;
            window = null;
            toClose.HideBubble();
            toClose.Close();
        }
    }

    private MascotBubbleWindow Window() => window ??= new MascotBubbleWindow(mascotWindow);
}
