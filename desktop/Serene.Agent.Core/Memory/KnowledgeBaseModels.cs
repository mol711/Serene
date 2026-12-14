#nullable enable
using Newtonsoft.Json;

namespace Serene.Agent.Core;

public static class KbFormat
{
    public const string CurrentVersion = "serene-kb-0.1";
    public const int MaxNoteIdLength = 64;
    public const int MaxUserCallNameLength = 20;
    public const int MaxUserFactTextLength = 200;
    public const int MaxActiveUserFacts = 50;
    public const int PromptMaxUserFacts = 20;
    public const int PromptMaxStories = 5;
    public const int StoryReviewDays = 30;
}

public static class KbKinds
{
    public const string Relationship = "relationship";
    public const string UserFact = "user_fact";
    public const string Story = "story";

    public static bool IsKnown(string? value) =>
        value is Relationship or UserFact or Story;
}

public static class KbStatuses
{
    public const string Adopted = "採用済み";
    public const string Provisional = "暫定採用";
    public const string Undecided = "未決定";

    public static bool IsKnown(string? value) =>
        value is Adopted or Provisional or Undecided;
}

public static class KbVerificationStatuses
{
    public const string Unverified = "未検証";
    public const string EvidenceReviewed = "根拠確認済み";
    public const string TargetVerified = "対象確認済み";

    public static bool IsKnown(string? value) =>
        value is Unverified or EvidenceReviewed or TargetVerified;
}

public static class KbSourceTypes
{
    public const string Conversation = "conversation";
    public const string WebSearch = "web_search";

    public static bool IsKnown(string? value) =>
        value is Conversation or WebSearch;
}

public static class KbRelationshipKeys
{
    public const string SpeechStyle = "speech_style";
    public const string UserCallName = "user_call_name";

    public static bool IsAllowed(string? key) =>
        key is SpeechStyle or UserCallName;
}

public static class KbSpeechStyles
{
    public const string Polite = "polite";
    public const string Casual = "casual";

    public static bool IsAllowed(string? value) =>
        value is Polite or Casual;
}

public static class KbUpdateOps
{
    public const string SetRelationship = "set_relationship";
    public const string RememberUserFact = "remember_user_fact";
    public const string Forget = "forget";

    public static bool IsAllowed(string? op) =>
        op is SetRelationship or RememberUserFact or Forget;
}

public sealed record KbSetting(string Key, string Value);

public sealed class KbSourceEntry
{
    [JsonProperty("source_id")]
    public string SourceId { get; set; } = string.Empty;

    [JsonProperty("type")]
    public string Type { get; set; } = string.Empty;

    [JsonProperty("title")]
    public string Title { get; set; } = string.Empty;

    [JsonProperty("entry_id", NullValueHandling = NullValueHandling.Ignore)]
    public string? EntryId { get; set; }

    [JsonProperty("url", NullValueHandling = NullValueHandling.Ignore)]
    public string? Url { get; set; }

    [JsonProperty("query", NullValueHandling = NullValueHandling.Ignore)]
    public string? Query { get; set; }

    [JsonProperty("recorded_at")]
    public string RecordedAt { get; set; } = string.Empty;
}

public sealed class KbSourceLedger
{
    [JsonProperty("format_version")]
    public string FormatVersion { get; set; } = KbFormat.CurrentVersion;

    [JsonProperty("sources")]
    public List<KbSourceEntry> Sources { get; set; } = new();
}

public sealed class KbNote
{
    public string FormatVersion { get; init; } = KbFormat.CurrentVersion;
    public string NoteId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string VerificationStatus { get; init; } = string.Empty;
    public string CreatedAt { get; init; } = string.Empty;
    public string UpdatedAt { get; init; } = string.Empty;
    public string? LastVerifiedAt { get; init; }
    public string? EvidenceReviewedAt { get; init; }
    public IReadOnlyList<string> Sources { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> RelatedNotes { get; init; } = Array.Empty<string>();
    public string? ReviewDueAt { get; init; }
    public KbSetting? Setting { get; init; }
    public string Body { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
}

public sealed record KbUpdate(
    string Op,
    string? Key = null,
    string? Value = null,
    string? Text = null,
    string? NoteId = null);

public sealed record KbValidationResult(bool IsValid, string? Error)
{
    public static KbValidationResult Ok() => new(true, null);
    public static KbValidationResult Fail(string error) => new(false, error);
}

public sealed class KbSnapshot
{
    public static readonly KbSnapshot Empty = new(
        Array.Empty<KbNote>(),
        new Dictionary<string, KbSourceEntry>(StringComparer.Ordinal));

    public KbSnapshot(
        IReadOnlyList<KbNote> notes,
        IReadOnlyDictionary<string, KbSourceEntry> sourcesById)
    {
        Notes = notes ?? Array.Empty<KbNote>();
        SourcesById = sourcesById ?? new Dictionary<string, KbSourceEntry>(StringComparer.Ordinal);
    }

    public IReadOnlyList<KbNote> Notes { get; }
    public IReadOnlyDictionary<string, KbSourceEntry> SourcesById { get; }
    public bool IsEmpty => Notes.Count == 0;
}
