#nullable enable
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

// Context handed to IDialogueResponder for a single user turn.
// A5 replaces DummyDialogueResponder with an LLM-backed implementation behind this single seam.
public sealed record DialogueRequest(
    string PersonaId,
    PersonaDocument? Persona,
    string ConversationId,
    string UserText,
    StatePayload? WorldState,
    IReadOnlyList<ConversationEntry> History,
    IModelClient? ModelClient = null,
    string? CorrelationId = null,
    IReadOnlyList<ToolDescriptor>? AvailableTools = null,
    IToolClient? ToolClient = null,
    ActionResultPayload? LastActionFailure = null,
    bool TasksEnabled = false,
    bool IsTaskRunning = false,
    KbSnapshot? KnowledgeBase = null);

public sealed record DialogueDecision(
    string ReplyText,
    Emotion? Emotion,
    ActionIntent? Intent,
    IReadOnlyList<KbUpdate>? KbUpdates = null);

public interface IDialogueResponder
{
    Task<DialogueDecision> RespondAsync(DialogueRequest request, CancellationToken cancellationToken = default);
}
