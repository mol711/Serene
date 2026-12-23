#nullable enable
using Serene.Agent.Core;

namespace Serene.Desktop;

internal enum ChatMessageRole
{
    User,
    Assistant
}

internal sealed record ChatHistoryItem(
    ChatMessageRole Role,
    string Text,
    string? EmotionDominant,
    long Timestamp);

// Builds a read-only display list of recent alternating user/assistant messages from conversations.json (message-contract §5.4).
internal static class ChatHistoryLoader
{
    public const int DefaultMaxTurns = 50;

    public static IReadOnlyList<ChatHistoryItem> LoadRecentMessages(
        PersonaStore personaStore,
        string personaId = PersonaStore.DefaultPersonaId,
        string conversationId = "main",
        int maxTurns = DefaultMaxTurns)
    {
        if (personaStore is null) throw new ArgumentNullException(nameof(personaStore));
        IReadOnlyList<ConversationEntry> entries = personaStore.LoadConversationDisplayCopy(personaId);
        return BuildDisplayMessages(entries, conversationId, maxTurns);
    }

    public static IReadOnlyList<ChatHistoryItem> BuildDisplayMessages(
        IReadOnlyList<ConversationEntry>? entries,
        string conversationId = "main",
        int maxTurns = DefaultMaxTurns)
    {
        if (entries is null || entries.Count == 0)
            return Array.Empty<ChatHistoryItem>();

        var validTurns = new List<ConversationEntry>();
        foreach (ConversationEntry? entry in entries)
        {
            if (entry is null) continue;
            // An entry without a conversationId is from before conversations were split: it belongs to "main",
            // never to a side conversation (F2-3).
            string entryConversationId = string.IsNullOrWhiteSpace(entry.ConversationId) ? "main" : entry.ConversationId;
            if (!string.IsNullOrWhiteSpace(conversationId) &&
                !string.Equals(entryConversationId, conversationId, StringComparison.Ordinal))
            {
                continue;
            }
            if (string.IsNullOrWhiteSpace(entry.UserText)) continue;
            if (entry.Reply is null || string.IsNullOrWhiteSpace(entry.Reply.Text)) continue;
            validTurns.Add(entry);
        }

        if (validTurns.Count == 0)
            return Array.Empty<ChatHistoryItem>();

        int start = maxTurns > 0 && validTurns.Count > maxTurns
            ? validTurns.Count - maxTurns
            : 0;

        var items = new List<ChatHistoryItem>((validTurns.Count - start) * 2);
        for (int i = start; i < validTurns.Count; i++)
        {
            ConversationEntry turn = validTurns[i];
            items.Add(new ChatHistoryItem(
                ChatMessageRole.User,
                turn.UserText,
                EmotionDominant: null,
                turn.Timestamp));
            items.Add(new ChatHistoryItem(
                ChatMessageRole.Assistant,
                turn.Reply.Text,
                turn.Reply.Emotion?.Dominant,
                turn.Timestamp));
        }

        return items;
    }
}
