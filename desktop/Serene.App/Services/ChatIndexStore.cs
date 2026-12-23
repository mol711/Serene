#nullable enable
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Shared;

namespace Serene.Desktop;

// F2-3 (2026-12-15): the list of side conversations, by persona and project. Only the list lives here
// (chats.json in the settings folder); what was said stays in Agent Core's conversations.json, keyed by conversationId.
//   { "version": 1, "personas": { "<personaId>": { "projects": [...], "conversations": [...] } } }
internal sealed record ChatProject(string Id, string Name, string? Workspace = null);

// Quote: the message a branch started from (U-8). It goes to the AI once, with the first message, then QuoteSent.
internal sealed record SideConversation(
    string Id,
    string Title,
    string ProjectId,
    long CreatedAt,
    string? Quote = null,
    bool QuoteSent = false);

internal sealed class ChatIndex
{
    public const string MainConversationId = "main";
    public const string SideConversationPrefix = "side-";

    public List<ChatProject> Projects { get; } = new();
    public List<SideConversation> Conversations { get; } = new();

    public ChatProject? FindProject(string id) => Projects.FirstOrDefault(p => p.Id == id);
    public SideConversation? FindConversation(string id) => Conversations.FirstOrDefault(c => c.Id == id);

    // An existing project with the same name (ignoring case and spaces at the ends) is reused.
    public ChatProject GetOrAddProject(string name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) throw new ArgumentException("A project needs a name.", nameof(name));
        ChatProject? existing = Projects.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        var project = new ChatProject(NewId("proj-"), trimmed);
        Projects.Add(project);
        return project;
    }

    public SideConversation AddConversation(string projectId, string title, string? quote, long createdAt)
    {
        if (FindProject(projectId) is null) throw new ArgumentException("Unknown project.", nameof(projectId));
        string trimmedQuote = (quote ?? string.Empty).Trim();
        var conversation = new SideConversation(
            NewId(SideConversationPrefix),
            string.IsNullOrWhiteSpace(title) ? DefaultTitle(trimmedQuote) : title.Trim(),
            projectId,
            createdAt,
            trimmedQuote.Length == 0 ? null : trimmedQuote);
        Conversations.Add(conversation);
        return conversation;
    }

    public SideConversation MarkQuoteSent(string conversationId)
    {
        int index = Conversations.FindIndex(c => c.Id == conversationId);
        if (index < 0) throw new ArgumentException("Unknown conversation.", nameof(conversationId));
        Conversations[index] = Conversations[index] with { QuoteSent = true };
        return Conversations[index];
    }

    public IEnumerable<SideConversation> ConversationsIn(string projectId) =>
        Conversations.Where(c => c.ProjectId == projectId).OrderBy(c => c.CreatedAt);

    public static string DefaultTitle(string? quote)
    {
        string text = (quote ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (text.Length == 0) return "新しい会話";
        return text.Length <= 20 ? text : text[..20] + "…";
    }

    private static string NewId(string prefix) => prefix + Guid.NewGuid().ToString("N")[..10];
}

internal sealed class ChatIndexStore
{
    public const string FileName = "chats.json";
    private readonly string path;
    private readonly object gate = new();

    public ChatIndexStore(string settingsDirectory)
    {
        path = Path.Combine(settingsDirectory, FileName);
    }

    public string FilePath => path;

    // A missing, unreadable or broken file is an empty list (the conversations themselves are not lost).
    public ChatIndex Load(string personaId, Action<string>? log = null)
    {
        var index = new ChatIndex();
        JObject? root;
        lock (gate)
        {
            root = ReadRoot(log);
        }
        if (root?["personas"]?[personaId] is not JObject persona) return index;

        if (persona["projects"] is JArray projects)
        {
            foreach (JObject item in projects.OfType<JObject>())
            {
                string? id = (string?)item["id"];
                string? name = (string?)item["name"];
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || index.FindProject(id) is not null) continue;
                index.Projects.Add(new ChatProject(id, name.Trim(), (string?)item["workspace"]));
            }
        }
        if (persona["conversations"] is JArray conversations)
        {
            foreach (JObject item in conversations.OfType<JObject>())
            {
                string? id = (string?)item["id"];
                string? projectId = (string?)item["projectId"];
                if (string.IsNullOrWhiteSpace(id) || !id.StartsWith(ChatIndex.SideConversationPrefix, StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(projectId) || index.FindProject(projectId) is null ||
                    index.FindConversation(id) is not null)
                {
                    log?.Invoke($"{FileName}: skipped a conversation entry that is not valid.");
                    continue;
                }
                long createdAt = 0;
                if (item["createdAt"] is JToken createdTok && createdTok.Type == JTokenType.Integer)
                {
                    try { createdAt = createdTok.Value<long>(); }
                    catch (Exception valueEx) when (valueEx is OverflowException or InvalidCastException or FormatException) { createdAt = 0; }
                }
                index.Conversations.Add(new SideConversation(
                    id,
                    string.IsNullOrWhiteSpace((string?)item["title"]) ? ChatIndex.DefaultTitle(null) : ((string)item["title"]!).Trim(),
                    projectId,
                    createdAt,
                    (string?)item["quote"],
                    item["quoteSent"]?.Type == JTokenType.Boolean && (bool)item["quoteSent"]!));
            }
        }
        return index;
    }

    // Writes this persona's list and keeps the other personas' lists as they are.
    public void Save(string personaId, ChatIndex index)
    {
        lock (gate)
        {
            JObject root = ReadRoot(log: null, rethrowIoErrors: true) ?? new JObject();
            root["version"] = 1;
            JObject personas = root["personas"] as JObject ?? new JObject();
            personas[personaId] = new JObject
            {
                ["projects"] = new JArray(index.Projects.Select(p => new JObject
                {
                    ["id"] = p.Id,
                    ["name"] = p.Name,
                    ["workspace"] = p.Workspace is null ? JValue.CreateNull() : new JValue(p.Workspace)
                })),
                ["conversations"] = new JArray(index.Conversations.Select(c => new JObject
                {
                    ["id"] = c.Id,
                    ["title"] = c.Title,
                    ["projectId"] = c.ProjectId,
                    ["createdAt"] = c.CreatedAt,
                    ["quote"] = c.Quote is null ? JValue.CreateNull() : new JValue(c.Quote),
                    ["quoteSent"] = c.QuoteSent
                }))
            };
            root["personas"] = personas;
            AtomicFile.WriteText(path, root.ToString(Formatting.Indented));
        }
    }

    private JObject? ReadRoot(Action<string>? log, bool rethrowIoErrors = false)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JToken.Parse(SettingsStore.ReadFileTextWithRetry(path)) as JObject;
        }
        catch (Exception ex) when (rethrowIoErrors && ex is IOException or UnauthorizedAccessException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log?.Invoke($"{FileName} could not be read ({ex.GetType().Name}); starting with an empty list.");
            return null;
        }
    }
}

// F2-3 (U-11): two conversation columns only when each gets at least MinPaneWidth (device-independent pixels).
internal static class ChatLayoutPolicy
{
    public const double MinPaneWidth = 420;
    public static bool CanShowSideBySide(double availableWidth) => availableWidth >= MinPaneWidth * 2;
}
