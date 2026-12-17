#nullable disable
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace Serene.Shared.Contract
{
    // Payloads of the hackathon message set (message-contract 5). Property names become camelCase in JSON.
    // A null member means "not specified": it is omitted when sending, and an omitted field reads back as null.
    // Integer fields that may be omitted are nullable for the same reason.

    // hello / hello.ack (3.3)
    public sealed class HelloPayload
    {
        public string Role { get; set; }
        public string ContractVersion { get; set; }
    }

    // session.start (5.4)
    public sealed class SessionStartPayload
    {
        public string PersonaId { get; set; }
        public string MemoryPath { get; set; }
        public string ConversationId { get; set; }
    }

    public sealed class SessionStartAckPayload
    {
        public string PersonaId { get; set; }
    }

    // dialogue.user_message (5.1)
    public sealed class DialogueUserMessagePayload
    {
        public string ConversationId { get; set; }
        public string Text { get; set; }
    }

    // dialogue.reply (5.1, 5.5)
    public sealed class DialogueReplyPayload
    {
        public string ConversationId { get; set; }
        public string Text { get; set; }
        public Emotion Emotion { get; set; }
    }

    public sealed class Emotion
    {
        // Keys are EmotionComponents values; each strength is 0..1.
        public Dictionary<string, double> Components { get; set; }
        public string Dominant { get; set; }
        public Mood Mood { get; set; }
    }

    public sealed class Mood
    {
        public double Valence { get; set; }
        public double Arousal { get; set; }
    }

    // model.generate (5.1)
    public sealed class ModelGeneratePayload
    {
        public const int DefaultTimeoutMs = 30000;
        public List<ModelMessage> Messages { get; set; }
        public int? TimeoutMs { get; set; }
    }

    public sealed class ModelMessage
    {
        public string Role { get; set; }
        public string Text { get; set; }
    }

    // model.generate.result (5.1, 5.6): either Text or Error.
    public sealed class ModelGenerateResultPayload
    {
        public string Text { get; set; }
        public ModelError Error { get; set; }
    }

    public sealed class ModelError
    {
        public string Code { get; set; }
        public string ProviderCode { get; set; }
        public string Message { get; set; }
    }

    // model.cancel (5.1)
    public sealed class ModelCancelPayload
    {
        public string TargetId { get; set; }
    }

    // action.intent (5.1, 6)
    public sealed class ActionIntentPayload
    {
        public const int DefaultLifetimeMs = 10000;
        public string DecisionId { get; set; }
        public long ExpiresAt { get; set; }
        public ActionIntent Intent { get; set; }
    }

    // One flat object: "name" plus the arguments that name takes (6.1).
    public sealed class ActionIntent
    {
        public string Name { get; set; }
        public string Expression { get; set; }
        public int? DurationMs { get; set; }
        public string FurnitureId { get; set; }
        public string GestureName { get; set; }
        public string Summary { get; set; }
        public string Workspace { get; set; }
        public string Kind { get; set; }
        public string Query { get; set; }
    }

    // action.result (5.1, 6.5)
    public sealed class ActionResultPayload
    {
        public string DecisionId { get; set; }
        public string Status { get; set; }
        public string Reason { get; set; }
        public string FurnitureId { get; set; }
    }

    // character.command (5.2)
    public sealed class CharacterCommandPayload
    {
        public string CommandId { get; set; }
        public string DecisionId { get; set; }
        public string Verb { get; set; }
        public CharacterCommandArgs Args { get; set; }
    }

    public sealed class CharacterCommandArgs
    {
        public string Expression { get; set; }
        public int? DurationMs { get; set; }
        public string FurnitureId { get; set; }
        public string Name { get; set; }
        public string ModelId { get; set; }
        public string TaskId { get; set; }
        // display.set (contract version 1.4): the mode the user chose, and whether a window over the wallpaper
        // switches to mascot mode by itself.
        public string DisplayMode { get; set; }
        // speech.mouth (contract version 1.7): mouth openness 0..1, one value per mouthFrameMs, played from receipt.
        // An empty list closes the mouth at once. See SpeechMouthRules.
        public int? MouthFrameMs { get; set; }
        public List<float> MouthLevels { get; set; }
        public bool? AutoMascot { get; set; }
        // ambient.pause (contract version 1.9, message-contract 5.12): pause duration in seconds (0..3600).
        public int? Seconds { get; set; }
    }

    // command.result (5.2)
    public sealed class CommandResultPayload
    {
        public string CommandId { get; set; }
        public string Status { get; set; }
        public string Reason { get; set; }
        public string FurnitureId { get; set; }
    }

    // agent.stopped, state.request: no content.
    public sealed class EmptyPayload
    {
    }

    // state.snapshot carries every group; state.changed carries only the groups that changed, each one whole (5.3).
    public sealed class StatePayload
    {
        public CharacterState Character { get; set; }
        public RoomState Room { get; set; }
        public List<FurnitureState> Furniture { get; set; }
        public List<ModelState> Models { get; set; }
    }

    // models[] in state.snapshot (5.3, 5.8, contract version 1.3).
    public sealed class ModelState
    {
        public string ModelId { get; set; }
        public string DisplayName { get; set; }
        public bool Bundled { get; set; }
        public bool Loaded { get; set; }
    }

    public sealed class CharacterState
    {
        public string Action { get; set; }
        public string Expression { get; set; }
        // Null means the character is not seated.
        public string SeatFurnitureId { get; set; }
        public string ControlledBy { get; set; }
        // Contract version 1.9 (message-contract 5.3, 5.12): current ambient activity (AmbientActivities) or null.
        public string Activity { get; set; }
        public string ModelId { get; set; }
        public long ObservedAt { get; set; }
    }

    public sealed class RoomState
    {
        public string Id { get; set; }
        public bool EditingFurniture { get; set; }
        // Contract version 1.4: the mode the renderer is shown in now (DisplayModes), and in mascot mode the still
        // image of the room (without the character) that Serene sets as the Windows wallpaper. Null when unknown.
        public string DisplayMode { get; set; }
        public string StillImagePath { get; set; }
        // Contract version 1.8 (ticket F2-4): in mascot mode, whether the cursor is on the character, and the
        // character box in screen pixels when it came on. Serene shows its icons next to the character. Null otherwise.
        public bool? MascotHover { get; set; }
        public ScreenRect MascotBox { get; set; }
        // Also 1.8: true while the character is dragged; Serene hides its icons at once. Null outside the mascot.
        public bool? MascotDragging { get; set; }
        // Contract version 1.10: in wallpaper mode, the monitor the wallpaper is on (screen pixels); Serene puts its
        // icons on that monitor. Null outside the wallpaper. mascot.move_display moves it to the next monitor.
        public ScreenRect WallpaperMonitor { get; set; }
        public long ObservedAt { get; set; }
    }

    // A rectangle on the screen in physical pixels (virtual-screen coordinates).
    public sealed class ScreenRect
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    public sealed class FurnitureState
    {
        public string FurnitureId { get; set; }
        public string DisplayName { get; set; }
        public List<string> Capabilities { get; set; }
        public bool Occupied { get; set; }
        public long ObservedAt { get; set; }
    }

    // error (5.1)
    public sealed class ErrorPayload
    {
        public string Code { get; set; }
        public string Message { get; set; }
        public string RelatedId { get; set; }
    }

    // tools.changed (5.1, 5.7, contract version 1.3)
    public sealed class ToolsChangedPayload
    {
        public List<ToolDescriptor> Tools { get; set; }
    }

    public sealed class ToolDescriptor
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public JObject InputSchema { get; set; }
    }

    // tool.call (5.1, 5.7, contract version 1.3)
    public sealed class ToolCallPayload
    {
        public string ConversationId { get; set; }
        public string Name { get; set; }
        public string ArgumentsJson { get; set; }
    }

    // tool.result (5.1, 5.7, contract version 1.3)
    public sealed class ToolResultPayload
    {
        public string Status { get; set; }
        public string Text { get; set; }
        public string Reason { get; set; }
    }

    // roster.set (5.2, 5.8, contract version 1.3)
    public sealed class RosterSetPayload
    {
        public List<RosterEntry> Entries { get; set; }
        public List<string> Order { get; set; }
        public string StartupModelId { get; set; }
    }

    public sealed class RosterEntry
    {
        public string ModelId { get; set; }
        public string DisplayName { get; set; }
        public string Path { get; set; }
    }

    // roster.set.result (5.2, 5.8, contract version 1.3)
    public sealed class RosterSetResultPayload
    {
        public List<RosterEntryResult> Entries { get; set; }
    }

    public sealed class RosterEntryResult
    {
        public string ModelId { get; set; }
        public string Status { get; set; }
        public string Reason { get; set; }
    }

    // task.started (5.1, 5.10, contract version 1.5)
    public sealed class TaskStartedPayload
    {
        public string TaskId { get; set; }
        public string DecisionId { get; set; }
        public string Summary { get; set; }
    }

    // task.finished (5.1, 5.10, 5.11, contract version 1.5, 1.6)
    // room.touched (contract version 1.11): Unity -> System, a click on a thing in the wallpaper.
    public sealed class RoomTouchedPayload
    {
        public string Target { get; set; }
        public long ObservedAt { get; set; }
    }

    public sealed class TaskFinishedPayload
    {
        public string TaskId { get; set; }
        public string Status { get; set; }
        public string Text { get; set; }
        public string Reason { get; set; }
        public TaskSearchResult Search { get; set; }
    }

    // task.finished.search (5.11, contract version 1.6)
    public sealed class TaskSearchResult
    {
        public string Query { get; set; }
        public string Summary { get; set; }
        public List<TaskSearchSource> Sources { get; set; }
        public string Origin { get; set; }
    }

    public sealed class TaskSearchSource
    {
        public string Label { get; set; }
        public string Url { get; set; }
    }
}
