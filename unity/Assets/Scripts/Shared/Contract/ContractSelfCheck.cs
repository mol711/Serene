#nullable disable
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Serene.Shared.Contract
{
    // The same check runs in the .NET regression tests and in Unity (Serene > Validate Project), so both
    // runtimes are shown to produce byte-identical JSON and framing with their own Newtonsoft.Json.
    public static class ContractSelfCheck
    {
        public const string ExpectedJson =
            "{\"contractVersion\":\"1.11\",\"id\":\"00000000-0000-0000-0000-0000000000a1\",\"kind\":\"response\"," +
            "\"type\":\"dialogue.reply\",\"replyTo\":\"00000000-0000-0000-0000-0000000000a0\",\"source\":\"agent\"," +
            "\"seq\":2,\"sentAt\":1796371203500,\"payload\":{\"conversationId\":\"main\",\"text\":\"おつかれさま\\\"\\\\\"," +
            "\"emotion\":{\"components\":{\"joy\":0.7,\"surprise\":0.25},\"dominant\":\"joy\",\"mood\":{\"valence\":-0.4,\"arousal\":0.5}}}}";

        // Returns null when every step matches, otherwise a description of the first mismatch.
        public static string Run()
        {
            var envelope = new Envelope
            {
                ContractVersion = ContractVersion.Current,
                Id = "00000000-0000-0000-0000-0000000000a1",
                Kind = MessageKind.Response,
                Type = MessageTypes.DialogueReply,
                ReplyTo = "00000000-0000-0000-0000-0000000000a0",
                CorrelationId = null,
                Source = MessageSource.Agent,
                Seq = 2,
                SentAt = 1796371203500,
                Payload = ContractJson.ToPayload(new DialogueReplyPayload
                {
                    ConversationId = "main",
                    Text = "おつかれさま\"\\",
                    Emotion = new Emotion
                    {
                        Components = new Dictionary<string, double> { { EmotionComponents.Joy, 0.7 }, { EmotionComponents.Surprise, 0.25 } },
                        Dominant = EmotionComponents.Joy,
                        Mood = new Mood { Valence = -0.4, Arousal = 0.5 }
                    }
                })
            };

            byte[] body = ContractJson.Encode(envelope);
            string json = Encoding.UTF8.GetString(body);
            if (json != ExpectedJson) return "Encoded JSON differs. Got: " + json;

            byte[] received;
            using (var stream = new MemoryStream())
            {
                MessageFraming.Write(stream, body);
                byte[] raw = stream.ToArray();
                if (raw.Length != body.Length + MessageFraming.HeaderSize || raw[0] != (byte)body.Length || raw[3] != 0)
                    return "Frame header is not a 4-byte little-endian length.";
                stream.Position = 0;
                received = MessageFraming.Read(stream);
                if (MessageFraming.Read(stream) != null) return "Stream should end after one frame.";
            }

            Envelope decoded = ContractJson.Decode(received);
            if (decoded.Id != envelope.Id || decoded.ReplyTo != envelope.ReplyTo || decoded.Seq != 2 || decoded.SentAt != 1796371203500 || decoded.CorrelationId != null)
                return "Decoded envelope differs.";
            if (!MessageCatalog.TryGet(decoded.Type, out MessageCatalog.Entry entry) || entry.PayloadType != typeof(DialogueReplyPayload) || entry.Kind != decoded.Kind)
                return "Catalog entry for dialogue.reply is wrong.";
            DialogueReplyPayload reply = decoded.ReadPayload<DialogueReplyPayload>();
            if (reply.Text != "おつかれさま\"\\" || reply.Emotion.Components[EmotionComponents.Surprise] != 0.25 || reply.Emotion.Mood.Valence != -0.4)
                return "Decoded payload differs.";

            const string withUnknownAndNull =
                "{\"contractVersion\":\"1.12\",\"id\":\"x\",\"kind\":\"command\",\"type\":\"action.intent\",\"correlationId\":null," +
                "\"source\":\"agent\",\"seq\":1,\"sentAt\":1,\"added\":true," +
                "\"payload\":{\"decisionId\":\"d\",\"expiresAt\":5,\"intent\":{\"name\":\"sit\",\"furnitureId\":null,\"added\":[1]}}}";
            Envelope intent = ContractJson.Decode(Encoding.UTF8.GetBytes(withUnknownAndNull));
            ActionIntentPayload action = intent.ReadPayload<ActionIntentPayload>();
            if (intent.CorrelationId != null || action.Intent.Name != IntentNames.Sit || action.Intent.FurnitureId != null || action.ExpiresAt != 5)
                return "Unknown fields or null values were not handled as 'not specified'.";
            if (ContractVersion.Check(intent.ContractVersion) != VersionCompatibility.MinorDiffers)
                return "Version 1.12 should be a minor difference.";

            try
            {
                ContractJson.Decode(Encoding.UTF8.GetBytes("{\"contractVersion\":\"1.0\",\"id\":\"y\",\"kind\":\"response\",\"type\":\"hello.ack\",\"source\":\"system\",\"seq\":1,\"sentAt\":1,\"payload\":{}}"));
                return "A response without replyTo was accepted.";
            }
            catch (ContractFormatException ex) when (ex.RelatedId == "y")
            {
            }
            return null;
        }
    }
}
