using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using Serene.Shared.Contract;

// message-contract 3.2 (framing), 3.3 (version), 4 (envelope and JSON rules) and 5 (payloads).
static class ContractTests
{
    // The "user message" example of message-contract 10, with a field a newer minor version might add.
    const string UserMessageJson = """
        {
          "contractVersion": "1.0",
          "id": "7f1c0000-0000-0000-0000-000000000001",
          "kind": "request",
          "type": "dialogue.user_message",
          "correlationId": "c-001",
          "source": "system",
          "seq": 12,
          "sentAt": 1796371200000,
          "futureField": { "nested": [1, 2] },
          "payload": { "conversationId": "main", "text": "今日はちょっと疲れた", "futureText": "x" }
        }
        """;

    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("contract self-check shared with Unity passes", Sync(() => Check(ContractSelfCheck.Run() == null, ContractSelfCheck.Run() ?? ""))),
        ("contract example decodes and unknown fields are skipped", Sync(DecodesExample)),
        ("contract encoding is camelCase, omits nulls, keeps dictionary keys", Sync(EncodingRules)),
        ("contract omitted and null fields read the same", Sync(NullAndOmittedAreEqual)),
        ("contract every message type round trips with its payload", Sync(EveryTypeRoundTrips)),
        ("contract catalog covers every message type constant", Sync(CatalogCoversAllTypes)),
        ("contract malformed envelopes are rejected with the readable id", Sync(RejectsMalformedEnvelopes)),
        ("contract malformed payloads raise ContractFormatException", Sync(RejectsMalformedPayloads)),
        ("contract unknown type decodes so it can be answered", Sync(UnknownTypeDecodes)),
        ("contract response helper keeps replyTo and correlationId", Sync(ResponseHelper)),
        ("contract version compatibility", Sync(VersionCompatibilityRules)),
        ("framing header is 4-byte little-endian length", Sync(FramingHeader)),
        ("framing round trips several messages sync and async", FramingRoundTrip),
        ("framing reassembles messages split into 1-byte reads", FramingFragmented),
        ("framing clean end, truncated header and truncated body", FramingEnds),
        ("framing enforces the 1 MiB limit before reading the body", FramingLimit),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }
    static T Throws<T>(Action action) where T : Exception
    {
        try { action(); } catch (T ex) { return ex; }
        throw new Exception("Expected " + typeof(T).Name);
    }
    static async Task<T> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); } catch (T ex) { return ex; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    static byte[] Utf8(string text) => new UTF8Encoding(false).GetBytes(text);

    static void DecodesExample()
    {
        Envelope envelope = ContractJson.Decode(Utf8(UserMessageJson));
        Check(envelope.ContractVersion == "1.0" && envelope.Kind == MessageKind.Request && envelope.Type == MessageTypes.DialogueUserMessage);
        Check(envelope.Id == "7f1c0000-0000-0000-0000-000000000001" && envelope.CorrelationId == "c-001" && envelope.ReplyTo == null);
        Check(envelope.Source == MessageSource.System && envelope.Seq == 12 && envelope.SentAt == 1796371200000);
        var payload = envelope.ReadPayload<DialogueUserMessagePayload>();
        Check(payload.ConversationId == "main" && payload.Text == "今日はちょっと疲れた");
    }

    static void EncodingRules()
    {
        var reply = new DialogueReplyPayload
        {
            ConversationId = "main",
            Text = "おつかれさま",
            Emotion = new Emotion
            {
                Components = new Dictionary<string, double> { [EmotionComponents.Joy] = 0.7, ["Mixed_Case"] = 0.1 },
                Dominant = EmotionComponents.Joy,
                Mood = new Mood { Valence = 0.4, Arousal = 0.5 }
            }
        };
        var request = Envelope.Create(MessageKind.Request, MessageTypes.DialogueUserMessage, MessageSource.System, 1, new DialogueUserMessagePayload { ConversationId = "main", Text = "x" });
        var envelope = Envelope.CreateResponse(request, MessageTypes.DialogueReply, MessageSource.Agent, 3, reply);
        envelope.CorrelationId = null;
        string json = Encoding.UTF8.GetString(ContractJson.Encode(envelope));
        JObject root = JObject.Parse(json);
        Check(!json.Contains('\n') && !json.Contains("null"), "No indentation and no null values: " + json);
        Check(root.ContainsKey("contractVersion") && root.ContainsKey("replyTo") && root.ContainsKey("sentAt") && !root.ContainsKey("correlationId"));
        Check(!root.ContainsKey("ContractVersion") && !root.ContainsKey("Payload"));
        JObject emotion = (JObject)root["payload"]!["emotion"]!;
        Check(emotion["components"]!["Mixed_Case"] != null && emotion["components"]!["joy"]!.Value<double>() == 0.7, "Dictionary keys must not be renamed");
        Check(emotion["mood"]!["valence"]!.Value<double>() == 0.4);
        Check(root["seq"]!.Type == JTokenType.Integer && root["sentAt"]!.Type == JTokenType.Integer);
        byte[] bytes = ContractJson.Encode(envelope);
        Check(!(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF), "No BOM");
    }

    static void NullAndOmittedAreEqual()
    {
        string withNull = """{"contractVersion":"1.0","id":"a","kind":"command","type":"action.intent","correlationId":null,"source":"agent","seq":1,"sentAt":5,"payload":{"decisionId":"d-001","expiresAt":10,"intent":{"name":"sit","furnitureId":null}}}""";
        string omitted = """{"contractVersion":"1.0","id":"a","kind":"command","type":"action.intent","source":"agent","seq":1,"sentAt":5,"payload":{"decisionId":"d-001","expiresAt":10,"intent":{"name":"sit"}}}""";
        foreach (string json in new[] { withNull, omitted })
        {
            Envelope envelope = ContractJson.Decode(Utf8(json));
            Check(envelope.CorrelationId == null);
            var payload = envelope.ReadPayload<ActionIntentPayload>();
            Check(payload.Intent.Name == IntentNames.Sit && payload.Intent.FurnitureId == null && payload.Intent.DurationMs == null && payload.ExpiresAt == 10);
        }
    }

    static object SamplePayload(Type type) => type.Name switch
    {
        nameof(HelloPayload) => new HelloPayload { Role = PeerRoles.Unity, ContractVersion = ContractVersion.Current },
        nameof(SessionStartPayload) => new SessionStartPayload { PersonaId = "shino", MemoryPath = @"C:\Users\x\AppData\Local\Serene\personas\shino", ConversationId = "main" },
        nameof(SessionStartAckPayload) => new SessionStartAckPayload { PersonaId = "shino" },
        nameof(DialogueUserMessagePayload) => new DialogueUserMessagePayload { ConversationId = "main", Text = "\"引用\" と \\ と 😀" },
        nameof(DialogueReplyPayload) => new DialogueReplyPayload { ConversationId = "main", Text = "ok" },
        nameof(ModelGeneratePayload) => new ModelGeneratePayload { Messages = new List<ModelMessage> { new ModelMessage { Role = ModelRoles.System, Text = "persona" }, new ModelMessage { Role = ModelRoles.User, Text = "hi" } }, TimeoutMs = 30000 },
        nameof(ModelGenerateResultPayload) => new ModelGenerateResultPayload { Error = new ModelError { Code = ModelErrorCodes.RateLimited, ProviderCode = "429", Message = "slow down" } },
        nameof(ModelCancelPayload) => new ModelCancelPayload { TargetId = "g-1" },
        nameof(ActionIntentPayload) => new ActionIntentPayload { DecisionId = "d-1", ExpiresAt = 1796371213500, Intent = new ActionIntent { Name = IntentNames.Express, Expression = Expressions.Happy, DurationMs = 6000 } },
        nameof(ActionResultPayload) => new ActionResultPayload { DecisionId = "d-1", Status = ResultStatus.Cancelled, Reason = ResultReasons.UserOverride },
        nameof(CharacterCommandPayload) => new CharacterCommandPayload { CommandId = "c-1", DecisionId = "d-1", Verb = CommandVerbs.ActionSitAt, Args = new CharacterCommandArgs() },
        nameof(CommandResultPayload) => new CommandResultPayload { CommandId = "c-1", Status = ResultStatus.Accepted, FurnitureId = "chair-01" },
        nameof(EmptyPayload) => new EmptyPayload(),
        nameof(StatePayload) => new StatePayload
        {
            Character = new CharacterState { Action = CharacterActions.Sitting, Expression = Expressions.Neutral, SeatFurnitureId = "chair-01", ControlledBy = ControlledBy.Agent, ModelId = "shino", ObservedAt = 1 },
            Room = new RoomState { Id = "room-1", EditingFurniture = true, ObservedAt = 1 },
            Furniture = new List<FurnitureState> { new FurnitureState { FurnitureId = "chair-01", DisplayName = "机の椅子", Capabilities = new List<string> { FurnitureCapabilities.Seat }, Occupied = true, ObservedAt = 1 } },
            Models = new List<ModelState> { new ModelState { ModelId = "mogana", DisplayName = "もがな", Bundled = true, Loaded = true } }
        },
        nameof(ErrorPayload) => new ErrorPayload { Code = ErrorCodes.UnknownType, Message = "?", RelatedId = "x" },
        nameof(ToolsChangedPayload) => new ToolsChangedPayload
        {
            Tools = new List<ToolDescriptor>
            {
                new ToolDescriptor
                {
                    Name = "dummy/echo",
                    Description = "Echo text",
                    InputSchema = JObject.Parse("""{"type":"object","properties":{"message":{"type":"string"}},"required":["message"]}""")
                }
            }
        },
        nameof(ToolCallPayload) => new ToolCallPayload { ConversationId = "main", Name = "dummy/echo", ArgumentsJson = """{"message":"hi"}""" },
        nameof(ToolResultPayload) => new ToolResultPayload { Status = ToolResultStatus.Ok, Text = "echo:hi" },
        nameof(RosterSetPayload) => new RosterSetPayload
        {
            Entries = new List<RosterEntry>
            {
                new RosterEntry { ModelId = "custom-a", DisplayName = "カスタムA", Path = @"C:\Users\x\AppData\Local\Serene\characters\custom-a.vrm" }
            },
            Order = new List<string> { "mogana", "sendagaya-shino", "custom-a" },
            StartupModelId = "custom-a"
        },
        nameof(RosterSetResultPayload) => new RosterSetResultPayload
        {
            Entries = new List<RosterEntryResult>
            {
                new RosterEntryResult { ModelId = "custom-a", Status = RosterResultStatus.Ok },
                new RosterEntryResult { ModelId = "broken-b", Status = RosterResultStatus.Failed, Reason = RosterFailureReasons.NotHumanoid }
            }
        },
        nameof(TaskStartedPayload) => new TaskStartedPayload { TaskId = "t-1", DecisionId = "d-1", Summary = "議事録を要約する" },
        nameof(TaskFinishedPayload) => new TaskFinishedPayload { TaskId = "t-1", Status = TaskFinishedStatus.Completed, Text = "要約しました。" },
        nameof(RoomTouchedPayload) => new RoomTouchedPayload { Target = TouchTargets.Clock, ObservedAt = 1 },
        _ => throw new Exception("No sample for " + type.Name)
    };

    static void EveryTypeRoundTrips()
    {
        long seq = 0;
        foreach (string type in AllTypeConstants())
        {
            Check(MessageCatalog.TryGet(type, out var entry), "Catalog misses " + type);
            object payload = SamplePayload(entry.PayloadType);
            string replyTo = entry.Kind == MessageKind.Response ? "req-1" : null;
            var sent = Envelope.Create(entry.Kind, type, MessageSource.System, ++seq, payload, "c-1", replyTo);
            Envelope received = ContractJson.Decode(ContractJson.Encode(sent));
            Check(received.Id == sent.Id && received.Type == type && received.Kind == entry.Kind && received.ReplyTo == replyTo && received.Seq == seq);
            object read = typeof(Envelope).GetMethod(nameof(Envelope.ReadPayload))!.MakeGenericMethod(entry.PayloadType).Invoke(received, null)!;
            // Re-serializing the read payload must give the same JSON as the original.
            Check(JToken.DeepEquals(ContractJson.ToPayload(read), ContractJson.ToPayload(payload)), "Payload changed for " + type);
        }
    }

    static IEnumerable<string> AllTypeConstants() =>
        typeof(MessageTypes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(field => (string)field.GetValue(null)!);

    static void CatalogCoversAllTypes()
    {
        var types = AllTypeConstants().ToList();
        Check(types.Count == 26 && types.Distinct().Count() == types.Count);
        foreach (string type in types) Check(MessageCatalog.IsKnown(type), type);
        Check(!MessageCatalog.IsKnown(null) && !MessageCatalog.IsKnown("Hello"));
    }

    static void RejectsMalformedEnvelopes()
    {
        JObject valid = JObject.Parse(UserMessageJson);
        var cases = new List<(string Label, byte[] Body, string RelatedId)>
        {
            ("not UTF-8", new byte[] { 0x7B, 0xFF, 0x7D }, null),
            ("empty", Array.Empty<byte>(), null),
            ("array", Utf8("[]"), null),
            ("trailing content", Utf8(valid.ToString() + " {}"), null),
            ("truncated", Utf8(valid.ToString()[..^2]), null),
        };
        void Mutate(string label, Action<JObject> change, string relatedId = "7f1c0000-0000-0000-0000-000000000001")
        {
            JObject copy = (JObject)valid.DeepClone(); change(copy);
            cases.Add((label, Utf8(copy.ToString()), relatedId));
        }
        foreach (string field in new[] { "contractVersion", "kind", "type", "source", "seq", "sentAt", "payload" })
            Mutate("missing " + field, o => o.Remove(field));
        Mutate("missing id", o => o.Remove("id"), null);
        Mutate("numeric id", o => o["id"] = 5, null);
        Mutate("empty type", o => o["type"] = "");
        Mutate("unknown kind", o => o["kind"] = "notify");
        Mutate("unknown source", o => o["source"] = "browser");
        Mutate("kind as number", o => o["kind"] = 0);
        Mutate("seq zero", o => o["seq"] = 0);
        Mutate("seq as string", o => o["seq"] = "12");
        Mutate("seq fractional", o => o["seq"] = 1.5);
        Mutate("sentAt too large", o => o["sentAt"] = JToken.Parse("99999999999999999999"));
        Mutate("payload null", o => o["payload"] = JValue.CreateNull());
        Mutate("payload array", o => o["payload"] = new JArray());
        Mutate("response without replyTo", o => { o["kind"] = "response"; o["type"] = "dialogue.reply"; });
        string deep = new string('[', 200) + new string(']', 200);
        cases.Add(("too deep", Utf8("{\"a\":" + deep + "}"), null));

        foreach (var c in cases)
        {
            ContractFormatException ex;
            try { ex = Throws<ContractFormatException>(() => ContractJson.Decode(c.Body)); }
            catch (Exception failure) { throw new Exception(c.Label + ": " + failure.Message, failure); }
            Check(ex.RelatedId == c.RelatedId, $"{c.Label}: RelatedId was '{ex.RelatedId}'");
        }
    }

    static void RejectsMalformedPayloads()
    {
        Envelope With(string payload) => ContractJson.Decode(Utf8(
            "{\"contractVersion\":\"1.0\",\"id\":\"p\",\"kind\":\"command\",\"type\":\"action.intent\",\"source\":\"agent\",\"seq\":1,\"sentAt\":1,\"payload\":" + payload + "}"));
        foreach (string payload in new[]
        {
            "{\"expiresAt\":\"soon\"}",
            "{\"expiresAt\":1.5e40}",
            "{\"intent\":\"sit\"}",
            "{\"intent\":{\"durationMs\":99999999999}}",
            "{\"intent\":{\"durationMs\":\"6000\",\"name\":[]}}",
        })
        {
            var ex = Throws<ContractFormatException>(() => With(payload).ReadPayload<ActionIntentPayload>());
            Check(ex.RelatedId == "p", payload);
        }
        Check(With("{}").ReadPayload<ActionIntentPayload>().Intent == null);
    }

    static void UnknownTypeDecodes()
    {
        string json = """{"contractVersion":"1.12","id":"u","kind":"event","type":"character.gesture_started","source":"unity","seq":4,"sentAt":1,"payload":{"name":"wave"}}""";
        Envelope envelope = ContractJson.Decode(Utf8(json));
        Check(!MessageCatalog.IsKnown(envelope.Type) && envelope.Id == "u");
        Check(ContractVersion.Check(envelope.ContractVersion) == VersionCompatibility.MinorDiffers);
        // Unknown vocabulary values inside a known type still read; validation is the receiver's job.
        string intent = """{"contractVersion":"1.0","id":"i","kind":"command","type":"action.intent","source":"agent","seq":1,"sentAt":1,"payload":{"decisionId":"d","expiresAt":1,"intent":{"name":"dance","expression":"smug"}}}""";
        var payload = ContractJson.Decode(Utf8(intent)).ReadPayload<ActionIntentPayload>();
        Check(payload.Intent.Name == "dance" && !IntentNames.IsKnown(payload.Intent.Name) && !Expressions.IsKnown(payload.Intent.Expression));
    }

    static void ResponseHelper()
    {
        var request = Envelope.Create(MessageKind.Request, MessageTypes.Hello, MessageSource.Unity, 1, new HelloPayload { Role = PeerRoles.Unity, ContractVersion = ContractVersion.Current }, "c-9");
        var response = Envelope.CreateResponse(request, MessageTypes.HelloAck, MessageSource.System, 1, null);
        Check(response.ReplyTo == request.Id && response.CorrelationId == "c-9" && response.Kind == MessageKind.Response);
        Check(response.Id != request.Id && Guid.TryParse(response.Id, out _));
        Check(response.Payload != null && response.Payload.Count == 0);
        long now = UnixTime.NowMilliseconds();
        Check(Math.Abs(response.SentAt - now) < 5000);
        Throws<ArgumentException>(() => ContractJson.ToPayload("not an object"));
    }

    static void VersionCompatibilityRules()
    {
        Check(ContractVersion.Current == "1.11");
        Check(ContractVersion.Check("1.11") == VersionCompatibility.Same);
        Check(ContractVersion.Check("1.9") == VersionCompatibility.MinorDiffers && ContractVersion.CanConnect("1.9"));
        Check(ContractVersion.Check("1.8") == VersionCompatibility.MinorDiffers && ContractVersion.CanConnect("1.8"));
        Check(ContractVersion.Check("1.5") == VersionCompatibility.MinorDiffers && ContractVersion.CanConnect("1.5"));
        Check(ContractVersion.Check("1.7") == VersionCompatibility.MinorDiffers && ContractVersion.CanConnect("1.7"));
        Check(ContractVersion.Check("1.4") == VersionCompatibility.MinorDiffers && ContractVersion.CanConnect("1.4"));
        Check(ContractVersion.Check("1.3") == VersionCompatibility.MinorDiffers && ContractVersion.CanConnect("1.3"));
        Check(ContractVersion.Check("1.2") == VersionCompatibility.MinorDiffers && ContractVersion.CanConnect("1.2"));
        Check(ContractVersion.Check("1.1") == VersionCompatibility.MinorDiffers && ContractVersion.CanConnect("1.1"));
        Check(ContractVersion.Check("1.0") == VersionCompatibility.MinorDiffers && ContractVersion.CanConnect("1.0"));
        Check(ContractVersion.Check("1.10") == VersionCompatibility.MinorDiffers && ContractVersion.CanConnect("1.10"));
        Check(ContractVersion.Check("1.12") == VersionCompatibility.MinorDiffers && ContractVersion.CanConnect("1.12"));
        Check(ContractVersion.Check("2.0") == VersionCompatibility.MajorDiffers && !ContractVersion.CanConnect("2.0"));
        Check(ContractVersion.Check("0.9") == VersionCompatibility.MajorDiffers);
        foreach (string invalid in new[] { null, "", "1", "1.0.0", "a.b", "1.", ".1", "-1.0", "+1.0", " 1.0", "1.0 ", "１.０", "9999999999.0" })
            Check(ContractVersion.Check(invalid) == VersionCompatibility.Invalid && !ContractVersion.CanConnect(invalid), "Invalid: " + invalid);
    }

    static void FramingHeader()
    {
        byte[] body = new byte[0x0102_03];
        byte[] frame = MessageFraming.Frame(body);
        Check(frame.Length == 4 + body.Length && frame[0] == 0x03 && frame[1] == 0x02 && frame[2] == 0x01 && frame[3] == 0x00);
        byte[] empty = MessageFraming.Frame(Array.Empty<byte>());
        Check(empty.SequenceEqual(new byte[4]));
    }

    static List<byte[]> SampleBodies() => new()
    {
        ContractJson.Encode(Envelope.Create(MessageKind.Event, MessageTypes.AgentStopped, MessageSource.System, 1, null)),
        Utf8("{\"日本語\":\"テキスト\"}"),
        Array.Empty<byte>(),
        new byte[MessageFraming.MaxBodyBytes],
    };

    static async Task FramingRoundTrip()
    {
        var bodies = SampleBodies();
        using var stream = new MemoryStream();
        MessageFraming.Write(stream, bodies[0]);
        await MessageFraming.WriteAsync(stream, bodies[1]);
        MessageFraming.Write(stream, bodies[2]);
        await MessageFraming.WriteAsync(stream, bodies[3]);
        stream.Position = 0;
        Check(MessageFraming.Read(stream)!.SequenceEqual(bodies[0]));
        Check((await MessageFraming.ReadAsync(stream))!.SequenceEqual(bodies[1]));
        Check((await MessageFraming.ReadAsync(stream))!.Length == 0);
        Check(MessageFraming.Read(stream)!.SequenceEqual(bodies[3]));
        Check(MessageFraming.Read(stream) == null && await MessageFraming.ReadAsync(stream) == null);
        Envelope decoded = ContractJson.Decode(bodies[0]);
        Check(decoded.Type == MessageTypes.AgentStopped);
    }

    static async Task FramingFragmented()
    {
        var bodies = SampleBodies().Take(2).ToList();
        byte[] all = bodies.SelectMany(MessageFraming.Frame).ToArray();
        using (var stream = new TrickleStream(all))
        {
            Check(MessageFraming.Read(stream)!.SequenceEqual(bodies[0]));
            Check(MessageFraming.Read(stream)!.SequenceEqual(bodies[1]));
            Check(MessageFraming.Read(stream) == null);
        }
        using (var stream = new TrickleStream(all))
        {
            Check((await MessageFraming.ReadAsync(stream))!.SequenceEqual(bodies[0]));
            Check((await MessageFraming.ReadAsync(stream))!.SequenceEqual(bodies[1]));
            Check(await MessageFraming.ReadAsync(stream) == null);
        }
    }

    static async Task FramingEnds()
    {
        byte[] frame = MessageFraming.Frame(Utf8("{}"));
        Check(MessageFraming.Read(new MemoryStream()) == null);
        Throws<EndOfStreamException>(() => MessageFraming.Read(new MemoryStream(frame[..3])));
        Throws<EndOfStreamException>(() => MessageFraming.Read(new MemoryStream(frame[..^1])));
        await ThrowsAsync<EndOfStreamException>(() => MessageFraming.ReadAsync(new MemoryStream(frame[..2])));
        await ThrowsAsync<EndOfStreamException>(() => MessageFraming.ReadAsync(new MemoryStream(frame[..^1])));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await ThrowsAsync<OperationCanceledException>(() => MessageFraming.ReadAsync(new MemoryStream(frame), cancelled.Token));
    }

    static async Task FramingLimit()
    {
        Throws<FrameTooLargeException>(() => MessageFraming.Frame(new byte[MessageFraming.MaxBodyBytes + 1]));
        foreach (uint length in new uint[] { MessageFraming.MaxBodyBytes + 1, uint.MaxValue })
        {
            byte[] header = BitConverter.GetBytes(length);
            if (!BitConverter.IsLittleEndian) Array.Reverse(header);
            // Only the header is present: the limit must be checked before waiting for (or allocating) the body.
            var ex = Throws<FrameTooLargeException>(() => MessageFraming.Read(new MemoryStream(header)));
            Check(ex.Length == length);
            await ThrowsAsync<FrameTooLargeException>(() => MessageFraming.ReadAsync(new MemoryStream(header)));
        }
    }

    // Returns at most one byte per read, like a pipe that delivers a message in pieces.
    sealed class TrickleStream : MemoryStream
    {
        public TrickleStream(byte[] data) : base(data) { }
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 1));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            base.ReadAsync(buffer, offset, Math.Min(count, 1), cancellationToken);
    }
}
