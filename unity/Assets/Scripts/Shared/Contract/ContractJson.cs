#nullable disable
using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace Serene.Shared.Contract
{
    // JSON rules of message-contract 4.1, shared by the desktop app, Agent Core, Unity and the regression tests.
    public static class ContractJson
    {
        public const int MaxDepth = 64;

        static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            // camelCase property names; dictionary keys (emotion components) are written as given.
            ContractResolver = new DefaultContractResolver
            {
                NamingStrategy = new CamelCaseNamingStrategy { ProcessDictionaryKeys = false, OverrideSpecifiedNames = true }
            },
            // Senders omit missing values; receivers treat omitted and null alike.
            NullValueHandling = NullValueHandling.Ignore,
            // Fields added by a newer minor version are skipped.
            MissingMemberHandling = MissingMemberHandling.Ignore,
            // Never turn strings into dates or trust type names from the wire.
            DateParseHandling = DateParseHandling.None,
            TypeNameHandling = TypeNameHandling.None,
            MaxDepth = MaxDepth,
            Formatting = Formatting.None
        };

        public static readonly JsonSerializer Serializer = JsonSerializer.Create(Settings);

        public static JObject ToPayload(object payload)
        {
            if (payload == null) return new JObject();
            if (payload is JObject json) return json;
            JToken token = JToken.FromObject(payload, Serializer);
            if (token is JObject result) return result;
            throw new ArgumentException("A payload must serialize to a JSON object.", nameof(payload));
        }

        public static byte[] Encode(Envelope envelope)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            if (envelope.Payload == null) envelope.Payload = new JObject();
            return StrictUtf8.GetBytes(JsonConvert.SerializeObject(envelope, Settings));
        }

        public static Envelope Decode(byte[] body) => Decode(body, 0, body?.Length ?? 0);

        // Reads and validates the envelope. The payload is left as JSON: look the type up in MessageCatalog,
        // then call Envelope.ReadPayload. An unknown type is not an error here (answer it with unknown_type).
        public static Envelope Decode(byte[] body, int offset, int count)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            string text;
            try
            {
                text = StrictUtf8.GetString(body, offset, count);
            }
            catch (DecoderFallbackException ex)
            {
                throw new ContractFormatException("Message body is not valid UTF-8.", null, ex);
            }

            JObject root;
            try
            {
                using (var reader = new JsonTextReader(new StringReader(text)))
                {
                    reader.DateParseHandling = DateParseHandling.None;
                    reader.MaxDepth = MaxDepth;
                    root = JObject.Load(reader);
                    if (reader.Read()) throw new JsonReaderException("Unexpected content after the JSON object.");
                }
            }
            catch (JsonException ex)
            {
                throw new ContractFormatException("Message body is not a JSON object: " + ex.Message, null, ex);
            }

            string id = OptionalString(root, "id");
            var envelope = new Envelope
            {
                ContractVersion = RequiredString(root, "contractVersion", id),
                Id = RequiredString(root, "id", id),
                Kind = RequiredString(root, "kind", id),
                Type = RequiredString(root, "type", id),
                ReplyTo = OptionalString(root, "replyTo"),
                CorrelationId = OptionalString(root, "correlationId"),
                Source = RequiredString(root, "source", id),
                Seq = RequiredInteger(root, "seq", id),
                SentAt = RequiredInteger(root, "sentAt", id)
            };

            if (!MessageKind.IsKnown(envelope.Kind)) throw new ContractFormatException($"Unknown kind '{envelope.Kind}'.", id);
            if (!MessageSource.IsKnown(envelope.Source)) throw new ContractFormatException($"Unknown source '{envelope.Source}'.", id);
            if (envelope.Seq < 1) throw new ContractFormatException("seq must start at 1.", id);
            if (envelope.Kind == MessageKind.Response && string.IsNullOrEmpty(envelope.ReplyTo))
                throw new ContractFormatException("A response needs replyTo.", id);

            if (!root.TryGetValue("payload", out JToken payload) || payload.Type != JTokenType.Object)
                throw new ContractFormatException("payload must be a JSON object.", id);
            envelope.Payload = (JObject)payload;
            return envelope;
        }

        static string OptionalString(JObject root, string name)
        {
            return root.TryGetValue(name, out JToken token) && token.Type == JTokenType.String ? (string)token : null;
        }

        static string RequiredString(JObject root, string name, string id)
        {
            string value = OptionalString(root, name);
            if (string.IsNullOrEmpty(value)) throw new ContractFormatException($"'{name}' must be a non-empty string.", id);
            return value;
        }

        static long RequiredInteger(JObject root, string name, string id)
        {
            if (!root.TryGetValue(name, out JToken token) || token.Type != JTokenType.Integer)
                throw new ContractFormatException($"'{name}' must be an integer.", id);
            try
            {
                return (long)token;
            }
            catch (OverflowException ex)
            {
                throw new ContractFormatException($"'{name}' is out of range.", id, ex);
            }
        }
    }

    // A message that does not follow the contract. RelatedId is the message id when it could be read,
    // so the receiver can answer with an "error" message (code invalid_message).
    public sealed class ContractFormatException : Exception
    {
        public ContractFormatException(string message, string relatedId, Exception inner = null) : base(message, inner)
        {
            RelatedId = relatedId;
        }

        public string RelatedId { get; }
    }
}
