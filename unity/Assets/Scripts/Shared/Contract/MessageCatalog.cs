#nullable disable
using System;
using System.Collections.Generic;

namespace Serene.Shared.Contract
{
    // Which kind and payload type each message type has (message-contract 5.1, 5.2).
    // A receiver reads the envelope, looks the type up here and converts the payload to that type (4.1).
    public static class MessageCatalog
    {
        public sealed class Entry
        {
            internal Entry(string type, string kind, Type payloadType)
            {
                MessageType = type;
                Kind = kind;
                PayloadType = payloadType;
            }

            public string MessageType { get; }
            public string Kind { get; }
            public Type PayloadType { get; }
        }

        static readonly Dictionary<string, Entry> Entries = Build(
            new Entry(MessageTypes.Hello, MessageKind.Request, typeof(HelloPayload)),
            new Entry(MessageTypes.HelloAck, MessageKind.Response, typeof(HelloPayload)),
            new Entry(MessageTypes.SessionStart, MessageKind.Request, typeof(SessionStartPayload)),
            new Entry(MessageTypes.SessionStartAck, MessageKind.Response, typeof(SessionStartAckPayload)),
            new Entry(MessageTypes.DialogueUserMessage, MessageKind.Request, typeof(DialogueUserMessagePayload)),
            new Entry(MessageTypes.DialogueReply, MessageKind.Response, typeof(DialogueReplyPayload)),
            new Entry(MessageTypes.ModelGenerate, MessageKind.Request, typeof(ModelGeneratePayload)),
            new Entry(MessageTypes.ModelGenerateResult, MessageKind.Response, typeof(ModelGenerateResultPayload)),
            new Entry(MessageTypes.ModelCancel, MessageKind.Command, typeof(ModelCancelPayload)),
            new Entry(MessageTypes.ActionIntent, MessageKind.Command, typeof(ActionIntentPayload)),
            new Entry(MessageTypes.ActionResult, MessageKind.Event, typeof(ActionResultPayload)),
            new Entry(MessageTypes.CharacterCommand, MessageKind.Command, typeof(CharacterCommandPayload)),
            new Entry(MessageTypes.CommandResult, MessageKind.Event, typeof(CommandResultPayload)),
            new Entry(MessageTypes.AgentStopped, MessageKind.Event, typeof(EmptyPayload)),
            new Entry(MessageTypes.StateSnapshot, MessageKind.Event, typeof(StatePayload)),
            new Entry(MessageTypes.StateChanged, MessageKind.Event, typeof(StatePayload)),
            new Entry(MessageTypes.StateRequest, MessageKind.Request, typeof(EmptyPayload)),
            new Entry(MessageTypes.Error, MessageKind.Event, typeof(ErrorPayload)),
            new Entry(MessageTypes.ToolsChanged, MessageKind.Event, typeof(ToolsChangedPayload)),
            new Entry(MessageTypes.ToolCall, MessageKind.Request, typeof(ToolCallPayload)),
            new Entry(MessageTypes.ToolResult, MessageKind.Response, typeof(ToolResultPayload)),
            new Entry(MessageTypes.RosterSet, MessageKind.Request, typeof(RosterSetPayload)),
            new Entry(MessageTypes.RosterSetResult, MessageKind.Response, typeof(RosterSetResultPayload)),
            new Entry(MessageTypes.TaskStarted, MessageKind.Event, typeof(TaskStartedPayload)),
            new Entry(MessageTypes.TaskFinished, MessageKind.Event, typeof(TaskFinishedPayload)),
            new Entry(MessageTypes.RoomTouched, MessageKind.Event, typeof(RoomTouchedPayload)));

        public static bool TryGet(string type, out Entry entry)
        {
            entry = null;
            return type != null && Entries.TryGetValue(type, out entry);
        }

        public static bool IsKnown(string type) => TryGet(type, out _);

        static Dictionary<string, Entry> Build(params Entry[] entries)
        {
            var map = new Dictionary<string, Entry>(StringComparer.Ordinal);
            foreach (Entry entry in entries) map.Add(entry.MessageType, entry);
            return map;
        }
    }
}
