#nullable disable
using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Serene.Shared.Contract
{
    // The common outer frame of every message (message-contract 4).
    public sealed class Envelope
    {
        public string ContractVersion { get; set; }
        public string Id { get; set; }
        public string Kind { get; set; }
        public string Type { get; set; }
        public string ReplyTo { get; set; }
        public string CorrelationId { get; set; }
        public string Source { get; set; }
        public long Seq { get; set; }
        public long SentAt { get; set; }
        public JObject Payload { get; set; }

        public static Envelope Create(string kind, string type, string source, long seq, object payload,
            string correlationId = null, string replyTo = null, long? sentAt = null)
        {
            return new Envelope
            {
                ContractVersion = Contract.ContractVersion.Current,
                Id = NewId(),
                Kind = kind,
                Type = type,
                ReplyTo = replyTo,
                CorrelationId = correlationId,
                Source = source,
                Seq = seq,
                SentAt = sentAt ?? UnixTime.NowMilliseconds(),
                Payload = ContractJson.ToPayload(payload)
            };
        }

        // A response answers one request: it carries the request's id as replyTo and keeps its correlationId.
        public static Envelope CreateResponse(Envelope request, string type, string source, long seq, object payload)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return Create(MessageKind.Response, type, source, seq, payload, request.CorrelationId, request.Id);
        }

        public static string NewId() => Guid.NewGuid().ToString();

        // Converts payload to the type registered for this message. Malformed content raises ContractFormatException.
        public T ReadPayload<T>() where T : class
        {
            try
            {
                return (Payload ?? new JObject()).ToObject<T>(ContractJson.Serializer);
            }
            catch (Exception ex) when (ex is JsonException || ex is ArgumentException || ex is FormatException || ex is OverflowException || ex is InvalidCastException)
            {
                throw new ContractFormatException($"Payload of '{Type}' is not a valid {typeof(T).Name}: {ex.Message}", Id, ex);
            }
        }
    }

    public static class UnixTime
    {
        public static long NowMilliseconds() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }
}
