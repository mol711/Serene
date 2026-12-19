#nullable disable
using System;

namespace Serene.Shared.Contract
{
    // Enumerated values travel as snake_case strings (message-contract 4.1). They are kept as string
    // constants instead of C# enums so that a value added by a newer minor version still parses and can be
    // answered (for example with unknown_intent) instead of failing the whole message.

    public static class MessageKind
    {
        public const string Request = "request";
        public const string Response = "response";
        public const string Command = "command";
        public const string Event = "event";
        static readonly string[] All = { Request, Response, Command, Event };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    public static class MessageSource
    {
        public const string Agent = "agent";
        public const string System = "system";
        public const string Unity = "unity";
        static readonly string[] All = { Agent, System, Unity };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    // message-contract 5.1 and 5.2.
    public static class MessageTypes
    {
        public const string Hello = "hello";
        public const string HelloAck = "hello.ack";
        public const string SessionStart = "session.start";
        public const string SessionStartAck = "session.start.ack";
        public const string DialogueUserMessage = "dialogue.user_message";
        public const string DialogueReply = "dialogue.reply";
        public const string ModelGenerate = "model.generate";
        public const string ModelGenerateResult = "model.generate.result";
        public const string ModelCancel = "model.cancel";
        public const string ActionIntent = "action.intent";
        public const string ActionResult = "action.result";
        public const string CharacterCommand = "character.command";
        public const string CommandResult = "command.result";
        public const string AgentStopped = "agent.stopped";
        public const string StateSnapshot = "state.snapshot";
        public const string StateChanged = "state.changed";
        public const string StateRequest = "state.request";
        public const string Error = "error";
        public const string ToolsChanged = "tools.changed";
        public const string ToolCall = "tool.call";
        public const string ToolResult = "tool.result";
        public const string RosterSet = "roster.set";
        public const string RosterSetResult = "roster.set.result";
        public const string TaskStarted = "task.started";
        public const string TaskFinished = "task.finished";
        // Contract version 1.11: the user clicked a thing in the room shown as the wallpaper (payload target: TouchTargets).
        public const string RoomTouched = "room.touched";
    }

    // What room.touched names (contract version 1.11). Serene decides what each one does.
    public static class TouchTargets
    {
        // The wall clock: Serene shows its timers (pomodoro, timer, stopwatch).
        public const string Clock = "clock";
        // The papers on the desk: Serene opens the text editor chosen in its settings.
        public const string DeskPapers = "desk_papers";
        static readonly string[] All = { Clock, DeskPapers };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    // Codes of the "error" message (message-contract 3.3, 4.1).
    public static class ErrorCodes
    {
        public const string UnknownType = "unknown_type";
        public const string InvalidMessage = "invalid_message";
        public const string VersionMismatch = "version_mismatch";
    }

    // Intent names (message-contract 6.1).
    public static class IntentNames
    {
        public const string Express = "express";
        public const string Idle = "idle";
        public const string Sit = "sit";
        public const string Work = "work";
        public const string Gesture = "gesture";
        // Mascot mode: move the character to the next monitor (the renderer refuses with not_possible otherwise).
        public const string MoveDisplay = "move_display";
        // Delegate a read-only background task to System Core's Task Runner (message-contract 5.10, 6.1, contract version 1.5).
        public const string DelegateTask = "delegate_task";
        static readonly string[] All = { Express, Idle, Sit, Work, Gesture, MoveDisplay, DelegateTask };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    // Gesture names (message-contract 6.1, contract version 1.1).
    public static class Gestures
    {
        public const string Wave = "wave";
        public const string Nod = "nod";
        public const string Stretch = "stretch";
        public const string Sleepy = "sleepy";
        public const string Think = "think";
        public const string Surprise = "surprise";
        static readonly string[] All = { Wave, Nod, Stretch, Sleepy, Think, Surprise };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    // Facial expressions: VRM 1.0 presets present on every model plus neutral (message-contract 6.1, 6.3-1).
    public static class Expressions
    {
        public const string Neutral = "neutral";
        public const string Happy = "happy";
        public const string Angry = "angry";
        public const string Sad = "sad";
        public const string Relaxed = "relaxed";
        public const string Surprised = "surprised";
        public const int DefaultDurationMs = 6000;
        static readonly string[] All = { Neutral, Happy, Angry, Sad, Relaxed, Surprised };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    // Unity-side verbs of character.command (message-contract 6.1, 5.8).
    public static class CommandVerbs
    {
        public const string ExpressionSet = "expression.set";
        public const string ActionIdle = "action.idle";
        public const string ActionSitAt = "action.sit_at";
        public const string ActionWorkAt = "action.work_at";
        public const string ActionGesture = "action.gesture";
        public const string ModelSet = "model.set";
        // To the next monitor: the mascot, or since contract version 1.10 the wallpaper too.
        public const string MascotMoveDisplay = "mascot.move_display";
        // Display mode of the renderer (contract version 1.4): args.displayMode and args.autoMascot.
        public const string DisplaySet = "display.set";
        // Mouth movement while Serene reads a reply aloud (contract version 1.7): args.mouthFrameMs and args.mouthLevels.
        public const string SpeechMouth = "speech.mouth";
        // Pause ambient idle behavior (contract version 1.9, message-contract 5.12): args.seconds (0..3600).
        public const string AmbientPause = "ambient.pause";
        static readonly string[] All = { ExpressionSet, ActionIdle, ActionSitAt, ActionWorkAt, ActionGesture, ModelSet, MascotMoveDisplay, DisplaySet, SpeechMouth, AmbientPause };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    // How the renderer is shown (contract version 1.4). room: an ordinary window. wallpaper: the room on the desktop,
    // above the icons. mascot: only the character, on a transparent topmost window (the room is a still wallpaper).
    public static class DisplayModes
    {
        public const string Room = "room";
        public const string Wallpaper = "wallpaper";
        public const string Mascot = "mascot";
        static readonly string[] All = { Room, Wallpaper, Mascot };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    // Result status of action.result and command.result (message-contract 6.5).
    public static class ResultStatus
    {
        public const string Accepted = "accepted";
        public const string Rejected = "rejected";
        public const string Completed = "completed";
        public const string Cancelled = "cancelled";
        public const string Failed = "failed";
        static readonly string[] All = { Accepted, Rejected, Completed, Cancelled, Failed };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
        public static bool IsFinal(string value) => value == Rejected || value == Completed || value == Cancelled || value == Failed;
    }

    public static class ResultReasons
    {
        // rejected
        public const string Expired = "expired";
        public const string UnknownIntent = "unknown_intent";
        public const string NotPossible = "not_possible";
        public const string Busy = "busy";
        public const string BusyTask = "busy_task";
        public const string Denied = "denied";
        public const string Disabled = "disabled";
        // cancelled
        public const string UserOverride = "user_override";
        public const string Superseded = "superseded";
        public const string LayoutChanged = "layout_changed";
        // failed
        public const string NoPath = "no_path";
        public const string NoFreeSeat = "no_free_seat";
        public const string UnityUnavailable = "unity_unavailable";
    }

    // model.generate.result error codes, independent of the provider (message-contract 5.6).
    public static class ModelErrorCodes
    {
        public const string AuthFailed = "auth_failed";
        public const string QuotaExceeded = "quota_exceeded";
        public const string RateLimited = "rate_limited";
        public const string BlockedBySafety = "blocked_by_safety";
        public const string Timeout = "timeout";
        public const string Network = "network";
        public const string Cancelled = "cancelled";
        public const string ProviderError = "provider_error";
        static readonly string[] All = { AuthFailed, QuotaExceeded, RateLimited, BlockedBySafety, Timeout, Network, Cancelled, ProviderError };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    public static class ModelRoles
    {
        public const string System = "system";
        public const string User = "user";
        public const string Assistant = "assistant";
        static readonly string[] All = { System, User, Assistant };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    // emotion.components and emotion.dominant (message-contract 5.5).
    public static class EmotionComponents
    {
        public const string Joy = "joy";
        public const string Sadness = "sadness";
        public const string Anger = "anger";
        public const string Surprise = "surprise";
        public const string Curiosity = "curiosity";
        public const string Boredom = "boredom";
    }

    // State values (message-contract 5.3).
    public static class CharacterActions
    {
        public const string Idle = "idle";
        public const string Walking = "walking";
        public const string Sitting = "sitting";
        public const string Working = "working";
        public const string Gesturing = "gesturing";
    }

    public static class ControlledBy
    {
        public const string Agent = "agent";
        public const string User = "user";
        public const string None = "none";
    }

    // character.activity values (message-contract 5.3, 5.12, contract version 1.9).
    public static class AmbientActivities
    {
        public const string Read = "read";
        public const string Doze = "doze";
        public const string SitBed = "sit_bed";
        public const string SitChair = "sit_chair";
        static readonly string[] All = { Read, Doze, SitBed, SitChair };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    public static class FurnitureCapabilities
    {
        public const string Seat = "seat";
        public const string StatusDisplay = "status_display";
    }

    public static class PeerRoles
    {
        public const string Agent = "agent";
        public const string Unity = "unity";
    }

    // tool.result status values (message-contract 5.7, contract version 1.3).
    public static class ToolResultStatus
    {
        public const string Ok = "ok";
        public const string Denied = "denied";
        public const string Failed = "failed";
        public const string Timeout = "timeout";
        static readonly string[] All = { Ok, Denied, Failed, Timeout };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    // roster.set.result status values (message-contract 5.8, contract version 1.3).
    public static class RosterResultStatus
    {
        public const string Ok = "ok";
        public const string Failed = "failed";
        static readonly string[] All = { Ok, Failed };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    // roster.set.result failure reasons (message-contract 5.8, contract version 1.3).
    public static class RosterFailureReasons
    {
        public const string FileNotFound = "file_not_found";
        public const string InvalidVrm = "invalid_vrm";
        public const string NotHumanoid = "not_humanoid";
        public const string TooLarge = "too_large";
        public const string DuplicateId = "duplicate_id";
        static readonly string[] All = { FileNotFound, InvalidVrm, NotHumanoid, TooLarge, DuplicateId };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    // task.finished status values (message-contract 5.10, contract version 1.5).
    public static class TaskFinishedStatus
    {
        public const string Completed = "completed";
        public const string Failed = "failed";
        public const string Cancelled = "cancelled";
        public const string Timeout = "timeout";
        static readonly string[] All = { Completed, Failed, Cancelled, Timeout };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    // task.finished failure reasons (message-contract 5.10, 5.11, contract version 1.5, 1.6).
    public static class TaskFailureReasons
    {
        public const string CliNotFound = "cli_not_found";
        public const string NotLoggedIn = "not_logged_in";
        public const string GateUnavailable = "gate_unavailable";
        public const string ProviderError = "provider_error";
        public const string InvalidSearchResult = "invalid_search_result";
    }

    // delegate_task workspace identifiers (message-contract 6.1, contract version 1.5).
    public static class TaskWorkspaces
    {
        public const string Default = "default";
        static readonly string[] All = { Default };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    // delegate_task kind values (message-contract 5.11, 6.1, contract version 1.6).
    public static class TaskKinds
    {
        public const string Task = "task";
        public const string Search = "search";
        static readonly string[] All = { Task, Search };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    // task.finished.search.origin values (message-contract 5.11, contract version 1.6).
    public static class SearchOrigins
    {
        public const string User = "user";
        public const string Auto = "auto";
        static readonly string[] All = { User, Auto };
        public static bool IsKnown(string value) => Vocabulary.Contains(All, value);
    }

    static class Vocabulary
    {
        public static bool Contains(string[] values, string value) =>
            value != null && Array.IndexOf(values, value) >= 0;
    }
}
