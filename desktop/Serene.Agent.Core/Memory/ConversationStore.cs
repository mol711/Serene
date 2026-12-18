#nullable enable
using System.IO;
using Newtonsoft.Json;
using Serene.Shared;
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

public sealed class ConversationEntry
{
    public string MessageId { get; set; } = string.Empty;
    public string ConversationId { get; set; } = string.Empty;
    public string UserText { get; set; } = string.Empty;
    public DialogueReplyPayload Reply { get; set; } = new();
    public long Timestamp { get; set; }
}

// Persists conversation turns atomically to <memoryPath>/conversations.json (message-contract 5.4, 7.2).
// Stores (messageId, reply) pairs so resent user messages receive the saved reply without re-generating.
public sealed class ConversationStore
{
    private sealed class ConversationFile
    {
        public int Version { get; set; } = 1;
        public string PersonaId { get; set; } = string.Empty;
        public List<ConversationEntry> Entries { get; set; } = new();
    }

    private readonly object gate = new();
    private readonly string personaId;
    private readonly string filePath;
    private readonly List<ConversationEntry> entries = new();
    private readonly Dictionary<string, ConversationEntry> byMessageId = new(StringComparer.Ordinal);

    public ConversationStore(string memoryPath, string personaId, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(personaId)) throw new ArgumentException("personaId is required.", nameof(personaId));
        this.personaId = personaId;
        filePath = MemoryPathGuard.ResolveInside(memoryPath, "conversations.json");
        Load(log);
    }

    public string FilePath => filePath;

    public int Count
    {
        get { lock (gate) return entries.Count; }
    }

    public bool TryGetReply(string messageId, out DialogueReplyPayload? reply)
    {
        if (string.IsNullOrEmpty(messageId))
        {
            reply = null;
            return false;
        }
        lock (gate)
        {
            if (byMessageId.TryGetValue(messageId, out ConversationEntry? entry) && entry.Reply is not null)
            {
                // Return a fresh clone so callers cannot mutate cached history.
                reply = ContractJson.ToPayload(entry.Reply).ToObject<DialogueReplyPayload>(ContractJson.Serializer);
                return reply is not null;
            }
            reply = null;
            return false;
        }
    }

    public IReadOnlyList<ConversationEntry> GetHistory(string conversationId)
    {
        lock (gate)
        {
            return entries
                .Where(e => string.Equals(e.ConversationId, conversationId, StringComparison.Ordinal))
                .ToList();
        }
    }

    public void SaveAssistantMessage(string messageId, string conversationId, DialogueReplyPayload reply, long timestamp) =>
        SaveTurn(messageId, conversationId, string.Empty, reply, timestamp);

    public void SaveTurn(string messageId, string conversationId, string userText, DialogueReplyPayload reply, long timestamp)
    {
        if (string.IsNullOrWhiteSpace(messageId)) throw new ArgumentException("messageId is required.", nameof(messageId));
        if (reply is null) throw new ArgumentNullException(nameof(reply));

        lock (gate)
        {
            var entry = new ConversationEntry
            {
                MessageId = messageId,
                ConversationId = conversationId,
                UserText = userText,
                Reply = ContractJson.ToPayload(reply).ToObject<DialogueReplyPayload>(ContractJson.Serializer) ?? reply,
                Timestamp = timestamp
            };
            if (!byMessageId.ContainsKey(messageId))
            {
                entries.Add(entry);
                byMessageId[messageId] = entry;
            }
            else
            {
                int index = entries.FindIndex(e => string.Equals(e.MessageId, messageId, StringComparison.Ordinal));
                if (index >= 0) entries[index] = entry;
                else entries.Add(entry);
                byMessageId[messageId] = entry;
            }

            var file = new ConversationFile
            {
                Version = 1,
                PersonaId = personaId,
                Entries = entries
            };
            string json = JsonConvert.SerializeObject(file, Formatting.Indented, ContractJson.Settings);
            AtomicFile.WriteText(filePath, json);
        }
    }

    private void Load(Action<string>? log)
    {
        if (!File.Exists(filePath)) return;
        try
        {
            string json = File.ReadAllText(filePath);
            var file = JsonConvert.DeserializeObject<ConversationFile>(json, ContractJson.Settings);
            if (file?.Entries is null) return;
            foreach (ConversationEntry entry in file.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.MessageId) || entry.Reply is null) continue;
                entries.Add(entry);
                byMessageId[entry.MessageId] = entry;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log?.Invoke($"Failed to load conversations.json (starting empty): {ex.Message}");
            entries.Clear();
            byMessageId.Clear();
        }
    }
}
