#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace Serene.Desktop;

internal sealed record ChatPersonaSnapshot(
    string PersonaId,
    string AssistantDisplayName,
    IReadOnlyList<ChatHistoryItem> Messages);

// UI-independent view state for the active persona's display name and read-only chat history (message-contract §5.4).
// Used by MainWindow on startup and persona switch, and tested headlessly in RegressionTests.
internal sealed class ChatPersonaViewState
{
    private readonly PersonaStore personaStore;
    private readonly ChatStrings strings;
    private readonly string conversationId;
    private readonly int maxTurns;
    private readonly Action<string> log;

    public ChatPersonaViewState(
        PersonaStore personaStore,
        ChatStrings? strings = null,
        string conversationId = "main",
        int maxTurns = ChatHistoryLoader.DefaultMaxTurns,
        Action<string>? log = null)
    {
        this.personaStore = personaStore ?? throw new ArgumentNullException(nameof(personaStore));
        this.strings = strings ?? ChatStrings.Default;
        this.conversationId = string.IsNullOrWhiteSpace(conversationId) ? "main" : conversationId;
        this.maxTurns = maxTurns;
        this.log = log ?? (_ => { });
        ActivePersonaId = PersonaStore.DefaultPersonaId;
        AssistantDisplayName = this.strings.SenderAssistant;
        Messages = Array.Empty<ChatHistoryItem>();
    }

    public string ActivePersonaId { get; private set; }
    public string AssistantDisplayName { get; private set; }
    public IReadOnlyList<ChatHistoryItem> Messages { get; private set; }

    public ChatPersonaSnapshot LoadPersona(string personaId)
    {
        string targetPersonaId = PersonaStore.IsValidPersonaId(personaId)
            ? personaId.Trim()
            : PersonaStore.DefaultPersonaId;

        try
        {
            personaStore.EnsurePersonaDirectory(targetPersonaId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            log($"Could not prepare persona '{targetPersonaId}': {ex.GetType().Name}");
        }

        string displayName = personaStore.ResolveAssistantDisplayName(targetPersonaId, strings);
        IReadOnlyList<ChatHistoryItem> messages = ChatHistoryLoader.LoadRecentMessages(
            personaStore,
            personaId: targetPersonaId,
            conversationId: conversationId,
            maxTurns: maxTurns);

        ActivePersonaId = targetPersonaId;
        AssistantDisplayName = displayName;
        Messages = messages;
        return new ChatPersonaSnapshot(targetPersonaId, displayName, messages);
    }
}
