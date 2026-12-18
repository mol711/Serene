#nullable enable
using System.Globalization;
using System.IO;
using System.Text;
using Serene.Shared;
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

// Manages per-persona Knowledge Base under <memoryPath>/kb/ (message-contract 5.4, K1):
//   kb/sources.json
//   kb/notes/<note_id>.md
//   kb/archive/<note_id>.md
// Every path goes through MemoryPathGuard, every write is validated before touching disk,
// and every write uses AtomicFile (write temp -> replace).
public sealed class PersonaKnowledgeBase
{
    private const int MaxSourceTitleLength = 60;

    private readonly object gate = new();
    private readonly string memoryRoot;
    private readonly string kbDirectory;
    private readonly string sourcesPath;
    private readonly string notesDirectory;
    private readonly string archiveDirectory;
    private readonly Func<DateTimeOffset> localClock;
    private readonly Action<string> log;

    private KbSourceLedger ledger = new();
    private readonly Dictionary<string, KbNote> activeNotesById = new(StringComparer.Ordinal);
    private bool ledgerCorrupt;
    private KbSnapshot snapshot = KbSnapshot.Empty;

    private PersonaKnowledgeBase(
        string memoryRoot,
        Func<DateTimeOffset> localClock,
        Action<string> log)
    {
        this.memoryRoot = memoryRoot;
        kbDirectory = MemoryPathGuard.ResolveInside(memoryRoot, "kb");
        sourcesPath = MemoryPathGuard.ResolveInside(memoryRoot, "kb", "sources.json");
        notesDirectory = MemoryPathGuard.ResolveInside(memoryRoot, "kb", "notes");
        archiveDirectory = MemoryPathGuard.ResolveInside(memoryRoot, "kb", "archive");
        this.localClock = localClock;
        this.log = log;
    }

    public string KbDirectory => kbDirectory;
    public string SourcesPath => sourcesPath;
    public string NotesDirectory => notesDirectory;
    public string ArchiveDirectory => archiveDirectory;

    public bool IsLedgerCorrupt
    {
        get { lock (gate) return ledgerCorrupt; }
    }

    public static PersonaKnowledgeBase Load(
        string memoryPath,
        Func<DateTimeOffset>? localClock = null,
        Action<string>? log = null)
    {
        string root = MemoryPathGuard.NormalizeRoot(memoryPath);
        var kb = new PersonaKnowledgeBase(
            root,
            localClock ?? (() => DateTimeOffset.Now),
            log ?? (_ => { }));
        kb.LoadFromDisk();
        return kb;
    }

    public KbSnapshot GetSnapshot()
    {
        lock (gate) return snapshot;
    }

    public int ApplyUpdates(
        IReadOnlyList<KbUpdate>? updates,
        string conversationMessageId,
        string? userText = null)
    {
        if (updates is null || updates.Count == 0)
            return 0;

        lock (gate)
        {
            if (ledgerCorrupt)
            {
                log("Skipped kbUpdates because kb/sources.json is corrupted.");
                return 0;
            }

            DateTimeOffset now = localClock();
            var today = new DateOnly(now.Year, now.Month, now.Day);
            string todayStr = KnowledgeBaseValidator.FormatIsoDate(today);
            string safeEntryId = string.IsNullOrWhiteSpace(conversationMessageId)
                ? "unknown"
                : conversationMessageId.Trim();

            int applied = 0;
            foreach (KbUpdate update in updates)
            {
                KbValidationResult validation = KnowledgeBaseValidator.ValidateKbUpdate(update);
                if (!validation.IsValid)
                {
                    log($"Rejected kbUpdate ({update?.Op ?? "null"}): {validation.Error}");
                    continue;
                }

                try
                {
                    bool ok = update.Op switch
                    {
                        KbUpdateOps.SetRelationship => ApplySetRelationship(update, safeEntryId, userText, today, todayStr),
                        KbUpdateOps.RememberUserFact => ApplyRememberUserFact(update, safeEntryId, userText, today, todayStr),
                        KbUpdateOps.Forget => ApplyForget(update),
                        _ => false
                    };
                    if (ok) applied++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                {
                    log($"Failed to apply kbUpdate ({update.Op}): {ex.Message}");
                }
            }

            if (applied > 0)
                RebuildSnapshot();

            return applied;
        }
    }

    public string? ApplySearchResult(TaskSearchResult? search)
    {
        if (search is null)
            return null;

        lock (gate)
        {
            if (ledgerCorrupt)
            {
                log("Skipped ApplySearchResult because kb/sources.json is corrupted.");
                return null;
            }

            string query = NormalizeSingleLine(search.Query);
            if (query.Length == 0 || query.Length > 100 || KnowledgeBaseValidator.ContainsSecretCandidate(query))
            {
                log("Rejected search result for KB: invalid query.");
                return null;
            }

            string summary = NormalizeStorySummary(search.Summary);
            if (summary.Length == 0 || KnowledgeBaseValidator.ContainsSecretCandidate(summary))
            {
                log("Rejected search result for KB: invalid summary.");
                return null;
            }

            if (search.Sources is null || search.Sources.Count == 0)
            {
                log("Rejected search result for KB: no sources.");
                return null;
            }

            DateTimeOffset now = localClock();
            var today = new DateOnly(now.Year, now.Month, now.Day);
            string todayStr = KnowledgeBaseValidator.FormatIsoDate(today);
            string reviewDueStr = KnowledgeBaseValidator.FormatIsoDate(today.AddDays(KbFormat.StoryReviewDays));

            KbSourceLedger workingLedger = CloneLedger(ledger);
            var addedSources = new List<(string SourceId, string Label)>();
            var seenUrls = new HashSet<string>(StringComparer.Ordinal);

            foreach (TaskSearchSource src in search.Sources)
            {
                if (src is null) continue;
                string label = NormalizeSingleLine(src.Label);
                string url = (src.Url ?? string.Empty).Trim();
                if (label.Length == 0 || url.Length == 0 || !seenUrls.Add(url))
                    continue;

                string sourceId = AllocateWebSearchSourceId(workingLedger, today);
                var entry = new KbSourceEntry
                {
                    SourceId = sourceId,
                    Type = KbSourceTypes.WebSearch,
                    Title = label,
                    Url = url,
                    Query = query,
                    RecordedAt = todayStr
                };

                KbValidationResult entryValidation = KnowledgeBaseValidator.ValidateSourceEntry(entry);
                if (!entryValidation.IsValid)
                {
                    log($"Skipped invalid web_search source for KB: {entryValidation.Error}");
                    continue;
                }

                workingLedger.Sources.Add(entry);
                addedSources.Add((sourceId, label));
            }

            if (addedSources.Count == 0)
            {
                log("Rejected search result for KB: no valid web_search sources remained.");
                return null;
            }

            string noteId = AllocateStoryNoteId(today);
            string title = query;
            var evidenceSb = new StringBuilder();
            evidenceSb.Append(todayStr).Append(" に「").Append(query).Append("」で検索した。");
            foreach ((string sourceId, string label) in addedSources)
            {
                evidenceSb.Append('\n').Append("- ").Append(label).Append('（').Append(sourceId).Append('）');
            }

            string body = BuildNoteBody(
                title,
                summary,
                evidenceSb.ToString(),
                new[] { $"- {todayStr}: 作成。" });

            var note = new KbNote
            {
                FormatVersion = KbFormat.CurrentVersion,
                NoteId = noteId,
                Title = title,
                Kind = KbKinds.Story,
                Status = KbStatuses.Provisional,
                VerificationStatus = KbVerificationStatuses.EvidenceReviewed,
                CreatedAt = todayStr,
                UpdatedAt = todayStr,
                LastVerifiedAt = null,
                EvidenceReviewedAt = todayStr,
                Sources = addedSources.Select(s => s.SourceId).ToList(),
                RelatedNotes = Array.Empty<string>(),
                ReviewDueAt = reviewDueStr,
                Setting = null,
                Body = body,
                Summary = summary
            };

            try
            {
                if (!CommitLedgerAndNote(workingLedger, note))
                    return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                log($"Failed to write story note '{noteId}': {ex.Message}");
                return null;
            }

            RebuildSnapshot();
            return noteId;
        }
    }

    private void LoadFromDisk()
    {
        lock (gate)
        {
            ledger = new KbSourceLedger();
            activeNotesById.Clear();
            ledgerCorrupt = false;
            snapshot = KbSnapshot.Empty;

            if (!Directory.Exists(kbDirectory))
            {
                log("KB folder not found; starting with empty KB.");
                return;
            }

            if (File.Exists(sourcesPath))
            {
                try
                {
                    string json = File.ReadAllText(sourcesPath, Encoding.UTF8);
                    if (!KnowledgeBaseValidator.TryParseAndValidateSourceLedger(json, out KbSourceLedger? parsed, out string? error) || parsed is null)
                    {
                        log($"Failed to load kb/sources.json (treating KB as empty): {error}");
                        ledgerCorrupt = true;
                        return;
                    }
                    ledger = parsed;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    log($"Failed to read kb/sources.json (treating KB as empty): {ex.Message}");
                    ledgerCorrupt = true;
                    return;
                }
            }

            if (!Directory.Exists(notesDirectory))
            {
                RebuildSnapshot();
                return;
            }

            var validSourceIds = new HashSet<string>(ledger.Sources.Select(s => s.SourceId), StringComparer.Ordinal);
            string[] files;
            try
            {
                files = Directory.GetFiles(notesDirectory, "*.md", SearchOption.TopDirectoryOnly);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"Failed to enumerate kb/notes (treating KB as empty): {ex.Message}");
                return;
            }

            foreach (string rawFile in files)
            {
                string fileName = Path.GetFileName(rawFile);
                string stem = Path.GetFileNameWithoutExtension(fileName);
                if (!KnowledgeBaseValidator.IsValidKebabId(stem))
                {
                    log($"Skipped KB note with invalid file name '{fileName}'.");
                    continue;
                }

                string guardedPath;
                try
                {
                    guardedPath = MemoryPathGuard.ResolveInside(memoryRoot, "kb", "notes", fileName);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    log($"Skipped KB note outside memoryPath '{fileName}': {ex.Message}");
                    continue;
                }

                try
                {
                    string content = File.ReadAllText(guardedPath, Encoding.UTF8);
                    if (!KnowledgeBaseValidator.TryParseNote(content, expectedNoteId: stem, validSourceIds, out KbNote? note, out string? error) || note is null)
                    {
                        log($"Skipped invalid KB note '{fileName}': {error}");
                        continue;
                    }
                    if (activeNotesById.ContainsKey(note.NoteId))
                    {
                        log($"Skipped duplicate KB note '{note.NoteId}'.");
                        continue;
                    }
                    activeNotesById[note.NoteId] = note;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    log($"Failed to read KB note '{fileName}': {ex.Message}");
                }
            }

            RebuildSnapshot();
        }
    }

    private bool ApplySetRelationship(
        KbUpdate update,
        string conversationMessageId,
        string? userText,
        DateOnly today,
        string todayStr)
    {
        string key = update.Key!;
        string value = update.Value!.Trim();

        string noteId;
        string title;
        string summary;
        if (key == KbRelationshipKeys.SpeechStyle)
        {
            noteId = "speech-style";
            title = "話し方";
            summary = value == KbSpeechStyles.Casual
                ? "利用者に頼まれて、敬語をやめて、ため口で話す。"
                : "利用者に頼まれて、敬語で話す。";
        }
        else if (key == KbRelationshipKeys.UserCallName)
        {
            noteId = "user-call-name";
            title = "利用者の呼び方";
            summary = $"利用者を「{value}」と呼ぶ。";
        }
        else
        {
            log($"Rejected set_relationship with unsupported key '{key}'.");
            return false;
        }

        KbSourceLedger workingLedger = CloneLedger(ledger);
        string sourceId = EnsureConversationSource(workingLedger, conversationMessageId, userText, today, todayStr);

        activeNotesById.TryGetValue(noteId, out KbNote? existing);
        string createdAt = existing?.CreatedAt ?? todayStr;
        var sources = new List<string>();
        if (existing is not null)
        {
            sources.AddRange(existing.Sources);
        }
        if (!sources.Contains(sourceId, StringComparer.Ordinal))
        {
            sources.Add(sourceId);
        }

        List<string> historyLines = existing is not null
            ? ExtractHistoryLines(existing.Body)
            : new List<string>();
        historyLines.Add(existing is null
            ? $"- {todayStr}: 作成。"
            : $"- {todayStr}: 更新（{value}）。");

        string body = BuildNoteBody(
            title,
            summary,
            $"{todayStr} の会話で、利用者が伝えた（{sourceId}）。",
            historyLines);

        var note = new KbNote
        {
            FormatVersion = KbFormat.CurrentVersion,
            NoteId = noteId,
            Title = title,
            Kind = KbKinds.Relationship,
            Status = KbStatuses.Adopted,
            VerificationStatus = KbVerificationStatuses.TargetVerified,
            CreatedAt = createdAt,
            UpdatedAt = todayStr,
            LastVerifiedAt = todayStr,
            EvidenceReviewedAt = null,
            Sources = sources,
            RelatedNotes = existing?.RelatedNotes ?? Array.Empty<string>(),
            ReviewDueAt = null,
            Setting = new KbSetting(key, value),
            Body = body,
            Summary = summary
        };

        return CommitLedgerAndNote(workingLedger, note);
    }

    private bool ApplyRememberUserFact(
        KbUpdate update,
        string conversationMessageId,
        string? userText,
        DateOnly today,
        string todayStr)
    {
        string factText = NormalizeSingleLine(update.Text);
        while (factText.StartsWith('#'))
            factText = factText[1..].TrimStart();
        if (factText.Length == 0 ||
            factText.Length > KbFormat.MaxUserFactTextLength ||
            KnowledgeBaseValidator.ContainsSecretCandidate(factText))
        {
            log("Rejected remember_user_fact after normalization.");
            return false;
        }

        KbSourceLedger workingLedger = CloneLedger(ledger);
        string sourceId = EnsureConversationSource(workingLedger, conversationMessageId, userText, today, todayStr);
        string noteId = AllocateUserFactNoteId(today);
        const string title = "利用者について";

        string body = BuildNoteBody(
            title,
            factText,
            $"{todayStr} の会話で、利用者が伝えた（{sourceId}）。",
            new[] { $"- {todayStr}: 作成。" });

        var note = new KbNote
        {
            FormatVersion = KbFormat.CurrentVersion,
            NoteId = noteId,
            Title = title,
            Kind = KbKinds.UserFact,
            Status = KbStatuses.Adopted,
            VerificationStatus = KbVerificationStatuses.TargetVerified,
            CreatedAt = todayStr,
            UpdatedAt = todayStr,
            LastVerifiedAt = todayStr,
            EvidenceReviewedAt = null,
            Sources = new[] { sourceId },
            RelatedNotes = Array.Empty<string>(),
            ReviewDueAt = null,
            Setting = null,
            Body = body,
            Summary = factText
        };

        if (!CommitLedgerAndNote(workingLedger, note))
            return false;

        EnforceUserFactLimit();
        return true;
    }

    private bool ApplyForget(KbUpdate update)
    {
        string noteId = update.NoteId!;
        if (!KnowledgeBaseValidator.IsValidKebabId(noteId))
        {
            log($"Rejected forget with invalid note_id '{noteId}'.");
            return false;
        }

        string notePath = ResolveNotePath(noteId);
        if (!File.Exists(notePath))
        {
            log($"Forget skipped: note '{noteId}' not found.");
            return false;
        }

        ArchiveExistingNote(noteId, notePath);
        return true;
    }

    private bool CommitLedgerAndNote(KbSourceLedger workingLedger, KbNote note)
    {
        KbValidationResult ledgerCheck = KnowledgeBaseValidator.ValidateSourceLedger(workingLedger);
        if (!ledgerCheck.IsValid)
        {
            log($"Rejected KB write (sources.json invalid): {ledgerCheck.Error}");
            return false;
        }

        var validSourceIds = new HashSet<string>(workingLedger.Sources.Select(s => s.SourceId), StringComparer.Ordinal);
        KbValidationResult noteCheck = KnowledgeBaseValidator.ValidateNote(note, expectedNoteId: note.NoteId, validSourceIds);
        if (!noteCheck.IsValid)
        {
            log($"Rejected KB write (note '{note.NoteId}' invalid): {noteCheck.Error}");
            return false;
        }

        string serializedNote = KnowledgeBaseValidator.SerializeNote(note);
        if (!KnowledgeBaseValidator.TryParseNote(serializedNote, expectedNoteId: note.NoteId, validSourceIds, out KbNote? reparsed, out string? parseError) || reparsed is null)
        {
            log($"Rejected KB write (serialized note '{note.NoteId}' failed re-parse): {parseError}");
            return false;
        }

        string serializedLedger = KnowledgeBaseValidator.SerializeSourceLedger(workingLedger);
        if (!KnowledgeBaseValidator.TryParseAndValidateSourceLedger(serializedLedger, out _, out string? ledgerParseError))
        {
            log($"Rejected KB write (serialized sources.json failed re-parse): {ledgerParseError}");
            return false;
        }

        string notePath = ResolveNotePath(note.NoteId);
        AtomicFile.WriteText(sourcesPath, serializedLedger);
        AtomicFile.WriteText(notePath, serializedNote);

        ledger = workingLedger;
        activeNotesById[reparsed.NoteId] = reparsed;
        return true;
    }

    private void EnforceUserFactLimit()
    {
        List<KbNote> facts = activeNotesById.Values
            .Where(n => n.Kind == KbKinds.UserFact)
            .OrderBy(n => n.CreatedAt, StringComparer.Ordinal)
            .ThenBy(n => n.UpdatedAt, StringComparer.Ordinal)
            .ThenBy(n => n.NoteId, StringComparer.Ordinal)
            .ToList();

        int excess = facts.Count - KbFormat.MaxActiveUserFacts;
        for (int i = 0; i < excess; i++)
        {
            KbNote oldest = facts[i];
            string notePath = ResolveNotePath(oldest.NoteId);
            ArchiveExistingNote(oldest.NoteId, notePath);
        }
    }

    private void ArchiveExistingNote(string noteId, string notePath)
    {
        string archivePath = ResolveArchivePath(noteId);
        if (File.Exists(notePath))
        {
            string content = File.ReadAllText(notePath, Encoding.UTF8);
            AtomicFile.WriteText(archivePath, content);
            File.Delete(notePath);
        }
        activeNotesById.Remove(noteId);
    }

    private string EnsureConversationSource(
        KbSourceLedger targetLedger,
        string entryId,
        string? userText,
        DateOnly today,
        string todayStr)
    {
        foreach (KbSourceEntry existing in targetLedger.Sources)
        {
            if (existing.Type == KbSourceTypes.Conversation &&
                string.Equals(existing.EntryId, entryId, StringComparison.Ordinal))
            {
                return existing.SourceId;
            }
        }

        string datePart = today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string prefix = $"conv-{datePart}-";
        int nextSeq = 1;
        foreach (KbSourceEntry existing in targetLedger.Sources)
        {
            if (existing.SourceId.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(existing.SourceId[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int seq) &&
                seq >= nextSeq)
            {
                nextSeq = seq + 1;
            }
        }

        string sourceId = string.Create(CultureInfo.InvariantCulture, $"{prefix}{nextSeq:0000}");
        string title = BuildSafeSourceTitle(userText);
        targetLedger.Sources.Add(new KbSourceEntry
        {
            SourceId = sourceId,
            Type = KbSourceTypes.Conversation,
            Title = title,
            EntryId = entryId,
            RecordedAt = todayStr
        });
        return sourceId;
    }

    private static string AllocateWebSearchSourceId(KbSourceLedger targetLedger, DateOnly today)
    {
        string datePart = today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string prefix = $"web-{datePart}-";
        int nextSeq = 1;
        foreach (KbSourceEntry existing in targetLedger.Sources)
        {
            if (existing.SourceId.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(existing.SourceId[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int seq) &&
                seq >= nextSeq)
            {
                nextSeq = seq + 1;
            }
        }
        return string.Create(CultureInfo.InvariantCulture, $"{prefix}{nextSeq:0000}");
    }

    private string AllocateStoryNoteId(DateOnly today)
    {
        string datePart = today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string prefix = $"story-{datePart}-";
        int nextSeq = 1;

        void Consider(string id)
        {
            if (id.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(id[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int seq) &&
                seq >= nextSeq)
            {
                nextSeq = seq + 1;
            }
        }

        foreach (string id in activeNotesById.Keys)
            Consider(id);

        ConsiderDirectoryIds(notesDirectory, Consider);
        ConsiderDirectoryIds(archiveDirectory, Consider);

        return string.Create(CultureInfo.InvariantCulture, $"{prefix}{nextSeq:0000}");
    }

    private static string NormalizeStorySummary(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);

        var cleanedLines = new List<string>();
        foreach (string rawLine in normalized.Split('\n'))
        {
            string line = NormalizeSingleLine(rawLine);
            if (line.Length == 0) continue;
            // Prevent embedded Markdown headings from breaking "## 要点" section parsing.
            while (line.StartsWith('#'))
                line = line[1..].TrimStart();
            if (line.Length > 0)
                cleanedLines.Add(line);
        }

        string joined = string.Join('\n', cleanedLines).Trim();
        return LlmDialogueResponder.TruncateSafe(joined, 600);
    }

    private string AllocateUserFactNoteId(DateOnly today)
    {
        string datePart = today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string prefix = $"user-fact-{datePart}-";
        int nextSeq = 1;

        void Consider(string id)
        {
            if (id.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(id[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int seq) &&
                seq >= nextSeq)
            {
                nextSeq = seq + 1;
            }
        }

        foreach (string id in activeNotesById.Keys)
            Consider(id);

        ConsiderDirectoryIds(notesDirectory, Consider);
        ConsiderDirectoryIds(archiveDirectory, Consider);

        return string.Create(CultureInfo.InvariantCulture, $"{prefix}{nextSeq:0000}");
    }

    private static void ConsiderDirectoryIds(string directory, Action<string> consider)
    {
        if (!Directory.Exists(directory)) return;
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*.md", SearchOption.TopDirectoryOnly))
            {
                consider(Path.GetFileNameWithoutExtension(file));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignore enumeration failures when probing existing sequence numbers.
        }
    }

    private string ResolveNotePath(string noteId)
    {
        if (!KnowledgeBaseValidator.IsValidKebabId(noteId))
            throw new ArgumentException($"Invalid note_id '{noteId}'.", nameof(noteId));
        return MemoryPathGuard.ResolveInside(memoryRoot, "kb", "notes", noteId + ".md");
    }

    private string ResolveArchivePath(string noteId)
    {
        if (!KnowledgeBaseValidator.IsValidKebabId(noteId))
            throw new ArgumentException($"Invalid note_id '{noteId}'.", nameof(noteId));
        return MemoryPathGuard.ResolveInside(memoryRoot, "kb", "archive", noteId + ".md");
    }

    private void RebuildSnapshot()
    {
        var sourcesById = new Dictionary<string, KbSourceEntry>(StringComparer.Ordinal);
        foreach (KbSourceEntry entry in ledger.Sources)
        {
            sourcesById[entry.SourceId] = new KbSourceEntry
            {
                SourceId = entry.SourceId,
                Type = entry.Type,
                Title = entry.Title,
                EntryId = entry.EntryId,
                Url = entry.Url,
                Query = entry.Query,
                RecordedAt = entry.RecordedAt
            };
        }

        List<KbNote> notes = activeNotesById.Values
            .OrderBy(n => n.NoteId, StringComparer.Ordinal)
            .ToList();
        snapshot = new KbSnapshot(notes, sourcesById);
    }

    private static KbSourceLedger CloneLedger(KbSourceLedger source) => new()
    {
        FormatVersion = source.FormatVersion,
        Sources = source.Sources.Select(e => new KbSourceEntry
        {
            SourceId = e.SourceId,
            Type = e.Type,
            Title = e.Title,
            EntryId = e.EntryId,
            Url = e.Url,
            Query = e.Query,
            RecordedAt = e.RecordedAt
        }).ToList()
    };

    private static string BuildSafeSourceTitle(string? userText)
    {
        string normalized = NormalizeSingleLine(userText);
        if (normalized.Length == 0 || KnowledgeBaseValidator.ContainsSecretCandidate(normalized))
            return "会話での発言";
        return LlmDialogueResponder.TruncateSafe(normalized, MaxSourceTitleLength);
    }

    private static string NormalizeSingleLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        bool prevSpace = false;
        foreach (char c in text)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                prevSpace = false;
            }
        }
        return sb.ToString().Trim();
    }

    private static string BuildNoteBody(
        string title,
        string summary,
        string evidence,
        IEnumerable<string> historyLines)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(title).Append('\n');
        sb.Append('\n');
        sb.Append("## 要点\n");
        sb.Append(summary).Append('\n');
        sb.Append('\n');
        sb.Append("## 根拠\n");
        sb.Append(evidence).Append('\n');
        sb.Append('\n');
        sb.Append("## 変更履歴\n");
        foreach (string line in historyLines)
        {
            sb.Append(line).Append('\n');
        }
        return sb.ToString();
    }

    private static List<string> ExtractHistoryLines(string? body)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(body)) return result;
        string normalized = body.Replace("\r\n", "\n", StringComparison.Ordinal);
        bool inHistory = false;
        foreach (string rawLine in normalized.Split('\n'))
        {
            string trimmed = rawLine.Trim();
            if (trimmed == "## 変更履歴")
            {
                inHistory = true;
                continue;
            }
            if (inHistory)
            {
                if (trimmed.StartsWith("## ", StringComparison.Ordinal))
                    break;
                if (trimmed.Length > 0)
                    result.Add(trimmed);
            }
        }
        return result;
    }
}
