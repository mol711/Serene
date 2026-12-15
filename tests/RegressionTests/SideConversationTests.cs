using Serene.Agent.Core;
using Serene.Desktop;
using Serene.Shared.Contract;

// F2-3 (2026-12-15): side conversations — the list file, the history split by conversationId,
// the side-by-side rule (U-11) and one awaited reply across conversations (U-9).
static class SideConversationTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("side conversations: chats.json round-trips per persona and keeps other personas", Sync(IndexRoundTrip)),
        ("side conversations: broken or invalid chats.json entries load as an empty or partial list", Sync(IndexBrokenAndInvalid)),
        ("side conversations: history splits by conversationId and legacy entries stay in main", Sync(HistorySplit)),
        ("side conversations: side by side only when both columns get 420", Sync(LayoutRule)),
        ("side conversations: a message waits while another conversation awaits its reply", OneReplyAtATime),
    };

    static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static void Temporary(Action<string> action)
    {
        string directory = Path.Combine(Path.GetTempPath(), "serene-sidechat-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally { Directory.Delete(directory, recursive: true); }
    }

    static void IndexRoundTrip() => Temporary(directory =>
    {
        var store = new ChatIndexStore(directory);
        Check(store.Load("mogana").Projects.Count == 0, "missing file is an empty list");

        var index = new ChatIndex();
        ChatProject project = index.GetOrAddProject("  旅行  ");
        Check(ReferenceEquals(project, index.GetOrAddProject("旅行")), "same name reuses the project");
        SideConversation branched = index.AddConversation(project.Id, "", "京都の紅葉はいつがいい？\n見頃を知りたい", 10);
        SideConversation plain = index.AddConversation(project.Id, "持ち物", null, 20);
        Check(branched.Id.StartsWith("side-") && branched.Id != plain.Id, "side- ids, unique");
        Check(branched.Title == "京都の紅葉はいつがいい？ 見頃を知りたい", "title from the quote: " + branched.Title);
        store.Save("mogana", index);

        var other = new ChatIndex();
        other.AddConversation(other.GetOrAddProject("仕事").Id, "議事録", null, 5);
        store.Save("shino", other);

        ChatIndex loaded = store.Load("mogana");
        Check(loaded.Projects.Single().Name == "旅行", "project name");
        Check(loaded.Conversations.Count == 2, "two conversations");
        SideConversation loadedBranch = loaded.FindConversation(branched.Id)!;
        Check(loadedBranch.Quote == "京都の紅葉はいつがいい？\n見頃を知りたい" && !loadedBranch.QuoteSent, "quote kept, not sent yet");
        Check(loaded.ConversationsIn(project.Id).Select(c => c.Id).SequenceEqual(new[] { branched.Id, plain.Id }), "ordered by creation");

        loaded.MarkQuoteSent(branched.Id);
        store.Save("mogana", loaded);
        Check(store.Load("mogana").FindConversation(branched.Id)!.QuoteSent, "quoteSent persists");
        Check(store.Load("shino").Conversations.Single().Title == "議事録", "the other persona's list is kept");
    });

    static void IndexBrokenAndInvalid() => Temporary(directory =>
    {
        var store = new ChatIndexStore(directory);
        File.WriteAllText(store.FilePath, "{ not json");
        var logs = new List<string>();
        Check(store.Load("mogana", logs.Add).Conversations.Count == 0, "broken file is empty");
        Check(logs.Count == 1, "broken file is logged");

        File.WriteAllText(store.FilePath, """
        { "version": 1, "personas": { "mogana": {
          "projects": [ { "id": "proj-a", "name": "A" }, { "id": "", "name": "no id" } ],
          "conversations": [
            { "id": "side-1", "title": "ok", "projectId": "proj-a", "createdAt": 1 },
            { "id": "main", "title": "not a side id", "projectId": "proj-a" },
            { "id": "side-2", "title": "unknown project", "projectId": "proj-x" },
            { "id": "side-1", "title": "duplicate", "projectId": "proj-a" } ] } } }
        """);
        ChatIndex index = store.Load("mogana");
        Check(index.Projects.Count == 1, "project without id skipped");
        Check(index.Conversations.Count == 1 && index.Conversations[0].Title == "ok", "only the valid conversation");
    });

    static void HistorySplit()
    {
        ConversationEntry Entry(string conversationId, string text, long time) => new()
        {
            MessageId = Guid.NewGuid().ToString("N"),
            ConversationId = conversationId,
            UserText = text,
            Reply = new DialogueReplyPayload { Text = "re:" + text, ConversationId = conversationId },
            Timestamp = time
        };
        var entries = new List<ConversationEntry>
        {
            Entry("", "legacy", 1),
            Entry("main", "big", 2),
            Entry("side-abc", "side", 3),
            Entry("side-def", "other side", 4)
        };
        IReadOnlyList<ChatHistoryItem> main = ChatHistoryLoader.BuildDisplayMessages(entries, "main");
        IReadOnlyList<ChatHistoryItem> side = ChatHistoryLoader.BuildDisplayMessages(entries, "side-abc");
        Check(main.Where(m => m.Role == ChatMessageRole.User).Select(m => m.Text).SequenceEqual(new[] { "legacy", "big" }), "main: legacy + main");
        Check(side.Where(m => m.Role == ChatMessageRole.User).Select(m => m.Text).SequenceEqual(new[] { "side" }), "side: only its own");
    }

    static void LayoutRule()
    {
        Check(!ChatLayoutPolicy.CanShowSideBySide(839), "839 is too narrow");
        Check(ChatLayoutPolicy.CanShowSideBySide(840), "840 fits two 420 columns");
    }

    static async Task OneReplyAtATime()
    {
        var mainReply = new TaskCompletionSource<(DialogueReplyPayload, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sentBySide = new List<string>();
        ChatTurnController? main = null;
        ChatTurnController? side = null;
        main = new ChatTurnController(
            (text, ct) => mainReply.Task,
            isAgentReady: () => true,
            isOtherTurnBusy: () => side!.IsWaitingForReply);
        side = new ChatTurnController(
            (text, ct) =>
            {
                sentBySide.Add(text);
                return Task.FromResult((new DialogueReplyPayload { Text = "ok" }, PersonaStore.DefaultPersonaId));
            },
            isAgentReady: () => true,
            isOtherTurnBusy: () => main!.IsWaitingForReply);
        main.TurnFinished += () => _ = side.SendQueuedAsync();

        Task mainTurn = main.SubmitAsync("big question", () => { }, _ => false);
        Check(main.IsWaitingForReply, "main waits");
        ChatSubmitOutcome outcome = await side.SubmitAsync("side 1", () => { }, _ => false);
        await side.SubmitAsync("side 2", () => { }, _ => false);
        Check(outcome == ChatSubmitOutcome.Queued && side.QueuedCount == 2, "side queues while main waits");
        Check(sentBySide.Count == 0, "nothing sent yet");
        Check(side.Messages.All(m => m.IsQueued), "queued badges");

        mainReply.SetResult((new DialogueReplyPayload { Text = "answer" }, PersonaStore.DefaultPersonaId));
        await mainTurn;
        for (int i = 0; i < 100 && sentBySide.Count == 0; i++) await Task.Delay(20);
        Check(sentBySide.SequenceEqual(new[] { "side 1\nside 2" }), "queued side messages go out together after main: " + string.Join("|", sentBySide));
        for (int i = 0; i < 100 && side.IsWaitingForReply; i++) await Task.Delay(20);
        Check(side.Messages.Count == 3 && side.Messages.All(m => !m.IsQueued), "two sent bubbles and one reply");
        Check(main.Messages.Count == 2, "main has its own question and answer only");
    }
}
