using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Versioning;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Desktop;
using Serene.Shared.Contract;

// U5 headless regression tests:
// - Sending while waiting displays queued user messages immediately with badge while sending only 1 dialogue.user_message at a time
// - After reply, queued messages merge with '\n' into a single next dialogue.user_message and their badges clear
// - Timeout / error / cancellation keeps queued messages unsent with badges; Retry sends failed message then queued messages in order
// - Queue caps at 5 items (6th rejected with queueFullNotice); persona switch discards queued items
// - Idle sending matches A7 behavior, and U4 tool approval allows queueing while waiting
[SupportedOSPlatform("windows")]
static class ChatInputWhileWaitingTests
{
    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("u5 queued messages appear immediately with badge, send one dialogue.user_message at a time, and merge with newline after reply", QueuedMessagesImmediateDisplayAndNewlineMerge),
        ("u5 failure keeps queued messages unsent and retry sends failed then queued in order", FailureRetainsQueueAndRetrySendsInOrder),
        ("u5 queue caps at 5 items rejecting 6th and persona switch discards queued items", QueueCapAtFiveAndPersonaSwitchDiscardsQueue),
        ("u5 persona switch that finishes before the reply is handled still discards queued items", PersonaSwitchFinishedBeforeReplyHandledDiscardsQueue),
        ("u5 idle send matches A7 flow and U4 tool approval allows queueing while waiting", IdleSendAndQueueDuringToolApproval),
    };

    static void Check(bool condition, string message = "Assertion failed") { if (!condition) throw new Exception(message); }

    static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 8000)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(20);
        }
    }

    static async Task TemporaryAsync(Func<string, Task> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-u5-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { await action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    sealed class FakeRuntimeBridge : IRuntimeCommandBridge
    {
        public bool IsConnected => true;
        public StatePayload State { get; set; } = new()
        {
            Character = new CharacterState
            {
                Action = CharacterActions.Idle,
                Expression = Expressions.Neutral,
                ControlledBy = ControlledBy.None,
                ModelId = "mogana",
                ObservedAt = 100
            },
            Room = new RoomState { Id = "cozy", ObservedAt = 100 }
        };
        public event Action<bool> ConnectionChanged { add { } remove { } }
        public event Action<StatePayload> StateSnapshotReceived { add { } remove { } }
        public event Action<StatePayload> StateChangedReceived;
        public event Action<CommandResultPayload> CommandResultReceived { add { } remove { } }

        public void PushModelChange(string modelId)
        {
            var payload = new StatePayload
            {
                Character = new CharacterState
                {
                    Action = CharacterActions.Idle,
                    Expression = Expressions.Neutral,
                    ControlledBy = ControlledBy.None,
                    ModelId = modelId,
                    ObservedAt = UnixTime.NowMilliseconds()
                }
            };
            State.Character = payload.Character;
            StateChangedReceived?.Invoke(payload);
        }

        public Task<CommandResultPayload> SendCommandAsync(string verb, CharacterCommandArgs args, string decisionId = null,
            string correlationId = null, CancellationToken cancellationToken = default, string commandId = null) =>
            Task.FromResult(new CommandResultPayload { CommandId = commandId ?? Envelope.NewId(), Status = ResultStatus.Completed });

        public Task<bool> SendAgentStoppedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    sealed class FakeInputBox
    {
        public string Text { get; set; } = string.Empty;
        public void Clear() => Text = string.Empty;
        public bool TryRestoreIfEmpty(string failedText)
        {
            if (!string.IsNullOrWhiteSpace(Text))
                return false;
            Text = failedText;
            return true;
        }
    }

    static Task QueuedMessagesImmediateDisplayAndNewlineMerge() => TemporaryAsync(async dir =>
    {
        var bridge = new FakeRuntimeBridge();
        using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), new PersonaStore(dir));

        var receivedTexts = new ConcurrentQueue<string>();
        var firstArrived = new TaskCompletionSource<Envelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFirstReply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondArrived = new TaskCompletionSource<Envelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowSecondReply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int inFlight = 0;
        int maxConcurrent = 0;

        var (sys, agent) = InMemoryChannel.CreatePair();
        Task serve = coordinator.ServeChannelAsync(sys);
        Task agentLoop = Task.Run(async () =>
        {
            Task read = agent.RunAsync(async env =>
            {
                if (env.Type == MessageTypes.SessionStart)
                {
                    SessionStartPayload p = env.ReadPayload<SessionStartPayload>();
                    await agent.RespondAsync(env, MessageTypes.SessionStartAck, new SessionStartAckPayload { PersonaId = p.PersonaId });
                }
                else if (env.Type == MessageTypes.DialogueUserMessage)
                {
                    int current = Interlocked.Increment(ref inFlight);
                    int prevMax;
                    do { prevMax = maxConcurrent; }
                    while (current > prevMax && Interlocked.CompareExchange(ref maxConcurrent, current, prevMax) != prevMax);

                    DialogueUserMessagePayload msg = env.ReadPayload<DialogueUserMessagePayload>();
                    receivedTexts.Enqueue(msg.Text);
                    if (receivedTexts.Count == 1)
                    {
                        firstArrived.TrySetResult(env);
                        _ = Task.Run(async () =>
                        {
                            await allowFirstReply.Task;
                            Interlocked.Decrement(ref inFlight);
                            await agent.RespondAsync(env, MessageTypes.DialogueReply, new DialogueReplyPayload
                            {
                                ConversationId = msg.ConversationId,
                                Text = "予定は会議だよ"
                            });
                        });
                    }
                    else if (receivedTexts.Count == 2)
                    {
                        secondArrived.TrySetResult(env);
                        _ = Task.Run(async () =>
                        {
                            await allowSecondReply.Task;
                            Interlocked.Decrement(ref inFlight);
                            await agent.RespondAsync(env, MessageTypes.DialogueReply, new DialogueReplyPayload
                            {
                                ConversationId = msg.ConversationId,
                                Text = "午後から雨なので傘があるといいよ"
                            });
                        });
                    }
                }
            });
            await agent.RequestAsync(MessageTypes.Hello,
                new HelloPayload { Role = PeerRoles.Agent, ContractVersion = ContractVersion.Current },
                TimeSpan.FromSeconds(5));
            await read;
        });

        await WaitUntil(() => coordinator.IsReady, "coordinator ready");

        var input = new FakeInputBox();
        var controller = new ChatTurnController(
            sendDialogueAsync: (text, ct) => coordinator.SendUserMessageWithPersonaAsync(text, cancellationToken: ct),
            isAgentReady: () => coordinator.IsReady,
            hasPendingPersonaSwitch: () => coordinator.HasPendingPersonaSwitch,
            strings: ChatStrings.Default,
            currentAgentPersonaId: () => coordinator.CurrentPersonaId);

        // 1. Send initial message -> appears immediately without queued badge, input clears, 1 dialogue.user_message sent.
        input.Text = "今日の予定は？";
        Task<ChatSubmitOutcome> firstSendTask = controller.SubmitAsync(input.Text, input.Clear, input.TryRestoreIfEmpty);
        await firstArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(input.Text == string.Empty, "Input must be cleared so user can type while waiting");
        Check(controller.IsWaitingForReply);
        Check(controller.Messages.Count == 1 && controller.Messages[0].IsUser && controller.Messages[0].Text == "今日の予定は？" && !controller.Messages[0].IsQueued);

        // 2. While waiting, send two follow-up messages -> both appear immediately with "送信待ち", still only 1 request sent.
        input.Text = "あと天気も";
        ChatSubmitOutcome q1 = await controller.SubmitAsync(input.Text, input.Clear, input.TryRestoreIfEmpty);
        Check(q1 == ChatSubmitOutcome.Queued && input.Text == string.Empty);

        input.Text = "傘はいる？";
        ChatSubmitOutcome q2 = await controller.SubmitAsync(input.Text, input.Clear, input.TryRestoreIfEmpty);
        Check(q2 == ChatSubmitOutcome.Queued && input.Text == string.Empty);

        await Task.Delay(120);
        Check(receivedTexts.Count == 1, $"Only 1 dialogue.user_message may be sent while waiting, got {receivedTexts.Count}");
        Check(controller.QueuedCount == 2);
        Check(controller.Messages.Count == 3);
        Check(controller.Messages[1].Text == "あと天気も" && controller.Messages[1].IsQueued && controller.Messages[1].QueuedLabel == "送信待ち");
        Check(controller.Messages[2].Text == "傘はいる？" && controller.Messages[2].IsQueued && controller.Messages[2].QueuedLabel == "送信待ち");

        // 3. Release reply 1 -> reply 1 added, badges removed (bubbles stay in sent order), and 2 queued items merge with '\n' into 1 request.
        allowFirstReply.TrySetResult();
        await secondArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        string[] sent = receivedTexts.ToArray();
        Check(sent.Length == 2);
        Check(sent[0] == "今日の予定は？");
        Check(sent[1] == "あと天気も\n傘はいる？", $"Expected newline-joined batch, got '{sent[1]}'");
        Check(controller.QueuedCount == 0);
        Check(!controller.Messages[1].IsQueued && !controller.Messages[2].IsQueued, "Queued badges must clear when batch is sent");
        Check(controller.Messages.Count == 4 && !controller.Messages[3].IsUser && controller.Messages[3].Text == "予定は会議だよ");

        // 4. Release reply 2 -> loop finishes cleanly, never more than 1 concurrent dialogue.user_message.
        allowSecondReply.TrySetResult();
        ChatSubmitOutcome firstOutcome = await firstSendTask.WaitAsync(TimeSpan.FromSeconds(5));
        Check(firstOutcome == ChatSubmitOutcome.Sent);
        Check(!controller.IsWaitingForReply);
        Check(maxConcurrent == 1, $"Agent must never receive >1 concurrent dialogue.user_message, got {maxConcurrent}");
        Check(controller.Messages.Count == 5 && !controller.Messages[4].IsUser && controller.Messages[4].Text == "午後から雨なので傘があるといいよ");

        await sys.DisposeAsync();
        await Task.WhenAll(serve, agentLoop).WaitAsync(TimeSpan.FromSeconds(5));
    });

    static async Task FailureRetainsQueueAndRetrySendsInOrder()
    {
        var sentTexts = new List<string>();
        var gate1 = new TaskCompletionSource<(DialogueReplyPayload, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate2 = new TaskCompletionSource<(DialogueReplyPayload, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate3 = new TaskCompletionSource<(DialogueReplyPayload, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        int callIndex = 0;

        var input = new FakeInputBox();
        var controller = new ChatTurnController(
            sendDialogueAsync: (text, ct) =>
            {
                sentTexts.Add(text);
                int idx = ++callIndex;
                return idx switch
                {
                    1 => gate1.Task,
                    2 => gate2.Task,
                    _ => gate3.Task
                };
            },
            isAgentReady: () => true,
            strings: ChatStrings.Default);

        // 1. Send "最初の発言" and queue "追伸1", "追伸2" while waiting.
        input.Text = "最初の発言";
        Task<ChatSubmitOutcome> firstSend = controller.SubmitAsync(input.Text, input.Clear, input.TryRestoreIfEmpty);
        Check(controller.IsWaitingForReply && sentTexts.Count == 1);

        input.Text = "追伸1";
        Check(await controller.SubmitAsync(input.Text, input.Clear, input.TryRestoreIfEmpty) == ChatSubmitOutcome.Queued);
        input.Text = "追伸2";
        Check(await controller.SubmitAsync(input.Text, input.Clear, input.TryRestoreIfEmpty) == ChatSubmitOutcome.Queued);

        // 2. Turn 1 times out -> failed bubble removed, failed text restored to input, queued items stay unsent with badges!
        gate1.TrySetException(new TimeoutException("timed out"));
        await firstSend.WaitAsync(TimeSpan.FromSeconds(5));

        Check(!controller.IsWaitingForReply);
        Check(sentTexts.Count == 1, "Queued messages must NOT be sent after failure");
        Check(input.Text == "最初の発言", $"Only failed text must be restored to input, got '{input.Text}'");
        Check(controller.LastFailedInputText == "最初の発言");
        Check(controller.ActiveError is { Code: ModelErrorCodes.Timeout, CanRetry: true });
        Check(controller.CanRetry);
        Check(controller.QueuedCount == 2);
        Check(controller.Messages.Count == 2);
        Check(controller.Messages[0].Text == "追伸1" && controller.Messages[0].IsQueued);
        Check(controller.Messages[1].Text == "追伸2" && controller.Messages[1].IsQueued);

        // 3. Retry -> sends "最初の発言" first (inserted before queued bubbles), then "追伸1\n追伸2" after reply 1!
        Task<ChatSubmitOutcome> retryTask = controller.RetryAsync(input.Text, input.Clear, input.TryRestoreIfEmpty);
        Check(controller.IsWaitingForReply && sentTexts.Count == 2 && sentTexts[1] == "最初の発言");
        Check(input.Text == string.Empty);
        Check(controller.Messages.Count == 3 && controller.Messages[0].Text == "最初の発言" && !controller.Messages[0].IsQueued);
        Check(controller.Messages[1].Text == "追伸1" && controller.Messages[1].IsQueued);
        Check(controller.Messages[2].Text == "追伸2" && controller.Messages[2].IsQueued);

        gate2.TrySetResult((new DialogueReplyPayload { ConversationId = "main", Text = "最初の返事" }, "mogana"));
        await WaitUntil(() => sentTexts.Count == 3, "queued batch sent after retry succeeded");
        Check(sentTexts[2] == "追伸1\n追伸2");
        Check(controller.QueuedCount == 0);
        Check(!controller.Messages[1].IsQueued && !controller.Messages[2].IsQueued);

        gate3.TrySetResult((new DialogueReplyPayload { ConversationId = "main", Text = "追伸への返事" }, "mogana"));
        await retryTask.WaitAsync(TimeSpan.FromSeconds(5));
        Check(!controller.IsWaitingForReply && controller.ActiveError == null);
        Check(controller.Messages.Count == 5);
        Check(controller.Messages[3].Text == "最初の返事" && controller.Messages[4].Text == "追伸への返事");

        // 4. Cancellation also keeps queued messages unsent with badges.
        var cancelGate = new TaskCompletionSource<(DialogueReplyPayload, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelSent = new List<string>();
        var cancelInput = new FakeInputBox();
        var cancelController = new ChatTurnController(
            sendDialogueAsync: (text, ct) =>
            {
                cancelSent.Add(text);
                return cancelGate.Task;
            },
            isAgentReady: () => true,
            strings: ChatStrings.Default);

        cancelInput.Text = "中断される発言";
        Task<ChatSubmitOutcome> cancelTurn = cancelController.SubmitAsync(cancelInput.Text, cancelInput.Clear, cancelInput.TryRestoreIfEmpty);
        cancelInput.Text = "残る待ち発言";
        Check(await cancelController.SubmitAsync(cancelInput.Text, cancelInput.Clear, cancelInput.TryRestoreIfEmpty) == ChatSubmitOutcome.Queued);

        cancelGate.TrySetCanceled();
        await cancelTurn.WaitAsync(TimeSpan.FromSeconds(5));
        Check(!cancelController.IsWaitingForReply);
        Check(cancelSent.Count == 1);
        Check(cancelController.QueuedCount == 1 && cancelController.Messages.Count == 1 && cancelController.Messages[0].Text == "残る待ち発言" && cancelController.Messages[0].IsQueued);

        // 5. If user already started typing a draft when failure occurs, draft is preserved and Retry still resends the failed text.
        var draftGate1 = new TaskCompletionSource<(DialogueReplyPayload, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var draftGate2 = new TaskCompletionSource<(DialogueReplyPayload, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var draftSent = new List<string>();
        var draftInput = new FakeInputBox();
        var draftController = new ChatTurnController(
            sendDialogueAsync: (text, ct) =>
            {
                draftSent.Add(text);
                return draftSent.Count == 1 ? draftGate1.Task : draftGate2.Task;
            },
            isAgentReady: () => true,
            strings: ChatStrings.Default);

        draftInput.Text = "失敗する発言";
        Task<ChatSubmitOutcome> draftTurn = draftController.SubmitAsync(draftInput.Text, draftInput.Clear, draftInput.TryRestoreIfEmpty);
        draftInput.Text = "書きかけの下書き";
        draftGate1.TrySetException(new ContractErrorException(new ErrorPayload { Code = ModelErrorCodes.Network, Message = "offline" }));
        await draftTurn.WaitAsync(TimeSpan.FromSeconds(5));
        Check(draftInput.Text == "書きかけの下書き", "User's in-progress draft must not be overwritten");
        Check(draftController.LastFailedInputText == "失敗する発言");

        Task<ChatSubmitOutcome> draftRetry = draftController.RetryAsync(draftInput.Text, draftInput.Clear, draftInput.TryRestoreIfEmpty);
        Check(draftSent.Count == 2 && draftSent[1] == "失敗する発言", "Retry must resend the failed text, not the unrelated draft");
        Check(draftInput.Text == "書きかけの下書き");
        draftGate2.TrySetResult((new DialogueReplyPayload { ConversationId = "main", Text = "届いたよ" }, "mogana"));
        await draftRetry.WaitAsync(TimeSpan.FromSeconds(5));
    }

    static Task QueueCapAtFiveAndPersonaSwitchDiscardsQueue() => TemporaryAsync(async dir =>
    {
        var bridge = new FakeRuntimeBridge();
        var personas = new PersonaStore(dir);
        var resolver = new PersonaResolver(fallbackPersonaId: "mogana");
        using var coordinator = new AgentCoordinator(
            bridge,
            new PermissionManager(),
            personas,
            defaultPersonaId: "mogana",
            personaResolver: resolver);

        var sentToAgent = new ConcurrentQueue<string>();
        var firstArrived = new TaskCompletionSource<Envelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFirstReply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var switchedToShino = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.PersonaChanged += id =>
        {
            if (id == "shino") switchedToShino.TrySetResult(id);
        };

        var (sys, agent) = InMemoryChannel.CreatePair();
        Task serve = coordinator.ServeChannelAsync(sys);
        Task agentLoop = Task.Run(async () =>
        {
            Task read = agent.RunAsync(async env =>
            {
                if (env.Type == MessageTypes.SessionStart)
                {
                    SessionStartPayload p = env.ReadPayload<SessionStartPayload>();
                    await agent.RespondAsync(env, MessageTypes.SessionStartAck, new SessionStartAckPayload { PersonaId = p.PersonaId });
                }
                else if (env.Type == MessageTypes.DialogueUserMessage)
                {
                    DialogueUserMessagePayload msg = env.ReadPayload<DialogueUserMessagePayload>();
                    sentToAgent.Enqueue(msg.Text);
                    firstArrived.TrySetResult(env);
                    _ = Task.Run(async () =>
                    {
                        await allowFirstReply.Task;
                        await agent.RespondAsync(env, MessageTypes.DialogueReply, new DialogueReplyPayload
                        {
                            ConversationId = msg.ConversationId,
                            Text = "もがなからの返事"
                        });
                    });
                }
            });
            await agent.RequestAsync(MessageTypes.Hello,
                new HelloPayload { Role = PeerRoles.Agent, ContractVersion = ContractVersion.Current },
                TimeSpan.FromSeconds(5));
            await read;
        });

        await WaitUntil(() => coordinator.IsReady, "coordinator ready");

        var input = new FakeInputBox();
        var controller = new ChatTurnController(
            sendDialogueAsync: (text, ct) => coordinator.SendUserMessageWithPersonaAsync(text, cancellationToken: ct),
            isAgentReady: () => coordinator.IsReady,
            hasPendingPersonaSwitch: () => coordinator.HasPendingPersonaSwitch,
            strings: ChatStrings.Default,
            currentAgentPersonaId: () => coordinator.CurrentPersonaId);

        // Start turn 1 on mogana.
        input.Text = "もがなへ";
        Task<ChatSubmitOutcome> turn1 = controller.SubmitAsync(input.Text, input.Clear, input.TryRestoreIfEmpty);
        await firstArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Queue 1..5 -> accepted; at 5, queue is full, Send disabled, and notice shown.
        for (int i = 1; i <= ChatTurnController.MaxQueuedMessages; i++)
        {
            input.Text = $"待ち{i}";
            ChatSubmitOutcome outcome = await controller.SubmitAsync(input.Text, input.Clear, input.TryRestoreIfEmpty);
            Check(outcome == ChatSubmitOutcome.Queued, $"Expected item {i} to queue, got {outcome}");
            Check(input.Text == string.Empty);
            if (i < ChatTurnController.MaxQueuedMessages)
            {
                Check(controller.CanSend && !controller.ShouldShowQueueFullNotice);
            }
        }
        Check(controller.QueuedCount == 5);
        Check(controller.IsQueueFull);
        Check(!controller.CanSend, "Send button must be disabled once 5 items are queued");
        Check(controller.ShouldShowQueueFullNotice, "Queue full notice must be shown once 5 items are queued");

        // 6th item must NOT enter the queue and input must stay untouched.
        input.Text = "待ち6は入らない";
        ChatSubmitOutcome sixth = await controller.SubmitAsync(input.Text, input.Clear, input.TryRestoreIfEmpty);
        Check(sixth == ChatSubmitOutcome.QueueFull, $"Expected QueueFull for 6th item, got {sixth}");
        Check(controller.QueuedCount == 5);
        Check(input.Text == "待ち6は入らない", "Rejected 6th item must remain in input box");
        Check(controller.Messages.All(m => m.Text != "待ち6は入らない"));

        // Switch Unity model to sendagaya-shino (persona "shino") while turn 1 is still in flight.
        bridge.PushModelChange("sendagaya-shino");
        await Task.Delay(100);
        Check(coordinator.HasPendingPersonaSwitch, "Coordinator should record pending persona switch while turn 1 is in flight");

        // Complete turn 1 -> queued items for mogana MUST be discarded and NEVER sent to shino!
        allowFirstReply.TrySetResult();
        await turn1.WaitAsync(TimeSpan.FromSeconds(5));
        await switchedToShino.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var viewState = new ChatPersonaViewState(personas, ChatStrings.Default);
        controller.ApplyPersonaSnapshot(viewState.LoadPersona("shino"));

        await Task.Delay(150);
        Check(controller.QueuedCount == 0, "Persona switch must clear queued items");
        Check(controller.CanSend && !controller.ShouldShowQueueFullNotice);
        Check(sentToAgent.Count == 1, $"Queued messages must NOT be sent after persona switch, sent={sentToAgent.Count}");
        Check(controller.ActivePersonaId == "shino");
        Check(controller.Messages.Count == 0, "Switched persona view must not contain discarded queued bubbles");

        await sys.DisposeAsync();
        await Task.WhenAll(serve, agentLoop).WaitAsync(TimeSpan.FromSeconds(5));
    });

    // Deterministic form of the race behind the flaky test above: the coordinator finishes session.start
    // (HasPendingPersonaSwitch is already false again) before the controller resumes after the reply.
    static async Task PersonaSwitchFinishedBeforeReplyHandledDiscardsQueue()
    {
        var sentTexts = new List<string>();
        var firstReply = new TaskCompletionSource<(DialogueReplyPayload, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        string agentPersonaId = "mogana";

        var input = new FakeInputBox();
        var controller = new ChatTurnController(
            sendDialogueAsync: (text, ct) =>
            {
                sentTexts.Add(text);
                return sentTexts.Count == 1
                    ? firstReply.Task
                    : Task.FromResult((new DialogueReplyPayload { ConversationId = "main", Text = "しのからの返事" }, agentPersonaId));
            },
            isAgentReady: () => true,
            hasPendingPersonaSwitch: () => false,
            strings: ChatStrings.Default,
            currentAgentPersonaId: () => agentPersonaId);

        input.Text = "もがなへ";
        Task<ChatSubmitOutcome> turn = controller.SubmitAsync(input.Text, input.Clear, input.TryRestoreIfEmpty);
        for (int i = 1; i <= 2; i++)
        {
            input.Text = $"待ち{i}";
            ChatSubmitOutcome outcome = await controller.SubmitAsync(input.Text, input.Clear, input.TryRestoreIfEmpty);
            Check(outcome == ChatSubmitOutcome.Queued, $"Expected item {i} to queue, got {outcome}");
        }

        // The coordinator has already switched to shino and cleared its pending switch.
        agentPersonaId = "shino";
        firstReply.TrySetResult((new DialogueReplyPayload { ConversationId = "main", Text = "もがなからの返事" }, "mogana"));
        ChatSubmitOutcome turnOutcome = await turn.WaitAsync(TimeSpan.FromSeconds(5));

        Check(turnOutcome == ChatSubmitOutcome.Sent);
        Check(sentTexts.Count == 1, $"Queued messages for mogana must NOT be sent after the switch to shino, sent={sentTexts.Count}");
        Check(controller.QueuedCount == 0, "Queued items must be discarded");
        Check(controller.Messages.All(m => !m.IsQueued && m.Text != "待ち1" && m.Text != "待ち2"), "Discarded queued bubbles must be removed");
        Check(!controller.IsWaitingForReply);
    }

    sealed class FakeMcpHostForApproval : IMcpToolHost
    {
        public McpToolApprovalGate Gate { get; } = new(approvalTimeout: TimeSpan.FromSeconds(30));
        public event Action AvailableToolsChanged { add { } remove { } }

        public IReadOnlyList<ToolDescriptor> GetAvailableToolDescriptors() => new List<ToolDescriptor>
        {
            new()
            {
                Name = "demo/lookup",
                Description = "Looks up data.",
                InputSchema = JObject.Parse("""{"type":"object","properties":{"q":{"type":"string"}},"required":["q"]}""")
            }
        };

        public async Task<ToolResultPayload> CallToolAsync(ToolCallPayload request, string personaDisplayName, CancellationToken cancellationToken = default)
        {
            McpToolApprovalOutcome outcome = await Gate.RequestApprovalAsync(
                request.ConversationId ?? "main",
                personaDisplayName,
                request.Name,
                request.ArgumentsJson,
                cancellationToken);
            return outcome == McpToolApprovalOutcome.Allowed
                ? new ToolResultPayload { Status = ToolResultStatus.Ok, Text = "lookup:晴れ" }
                : new ToolResultPayload { Status = ToolResultStatus.Denied, Reason = "user_denied" };
        }

        public void CancelPendingApprovalsForConversation(string conversationId) => Gate.CancelForConversation(conversationId);
    }

    sealed class ScriptedProvider : IModelProvider
    {
        private readonly Func<ModelGeneratePayload, string> handler;
        public ScriptedProvider(Func<ModelGeneratePayload, string> handler) => this.handler = handler;
        public Task<ModelGenerateResultPayload> GenerateAsync(ModelGeneratePayload request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModelGenerateResultPayload { Text = handler(request) });
        public void Dispose() { }
    }

    static string ReplyJson(string reply, string toolName = null, string toolArgs = null)
    {
        var obj = new JObject
        {
            ["reply"] = reply,
            ["emotion"] = new JObject
            {
                ["components"] = new JObject
                {
                    [EmotionComponents.Joy] = 0.7,
                    [EmotionComponents.Sadness] = 0.0,
                    [EmotionComponents.Anger] = 0.0,
                    [EmotionComponents.Surprise] = 0.0,
                    [EmotionComponents.Curiosity] = 0.2,
                    [EmotionComponents.Boredom] = 0.0
                },
                ["dominant"] = EmotionComponents.Joy,
                ["mood"] = new JObject { ["valence"] = 0.5, ["arousal"] = 0.4 }
            },
            ["intent"] = new JObject { ["name"] = IntentNames.Express }
        };
        if (toolName != null)
        {
            obj["toolCall"] = new JObject
            {
                ["name"] = toolName,
                ["argumentsJson"] = toolArgs ?? "{}"
            };
        }
        return obj.ToString(Formatting.None);
    }

    static Task IdleSendAndQueueDuringToolApproval() => TemporaryAsync(async dir =>
    {
        // Part 1: Idle send without waiting behaves identically to A7 (normal reply + emotion label + error without retry for auth_failed).
        var idleInput = new FakeInputBox();
        int idleCall = 0;
        var idleController = new ChatTurnController(
            sendDialogueAsync: (text, ct) =>
            {
                idleCall++;
                if (idleCall == 1)
                {
                    return Task.FromResult((
                        new DialogueReplyPayload
                        {
                            ConversationId = "main",
                            Text = "こんにちは！",
                            Emotion = new Emotion { Dominant = EmotionComponents.Joy }
                        },
                        "mogana"));
                }
                throw new ContractErrorException(new ErrorPayload { Code = ModelErrorCodes.AuthFailed, Message = "no key" });
            },
            isAgentReady: () => true,
            strings: ChatStrings.Default);

        idleInput.Text = "やあ";
        ChatSubmitOutcome o1 = await idleController.SubmitAsync(idleInput.Text, idleInput.Clear, idleInput.TryRestoreIfEmpty);
        Check(o1 == ChatSubmitOutcome.Sent && idleInput.Text == string.Empty && !idleController.IsWaitingForReply);
        Check(idleController.Messages.Count == 2);
        Check(idleController.Messages[0].IsUser && idleController.Messages[0].Text == "やあ" && !idleController.Messages[0].IsQueued);
        Check(!idleController.Messages[1].IsUser && idleController.Messages[1].Text == "こんにちは！" && idleController.Messages[1].EmotionLabel == "うれしい");

        idleInput.Text = "キーなしテスト";
        await idleController.SubmitAsync(idleInput.Text, idleInput.Clear, idleInput.TryRestoreIfEmpty);
        Check(idleInput.Text == "キーなしテスト", "Failed idle send must restore input text");
        Check(idleController.ActiveError is { Code: ModelErrorCodes.AuthFailed, CanRetry: false } && !idleController.CanRetry);

        // Part 2: U4 tool approval card in progress -> user can still queue a message, approval still works, queued message sends after turn 1 reply!
        var bridge = new FakeRuntimeBridge();
        var personas = new PersonaStore(dir);
        var mcpHost = new FakeMcpHostForApproval();
        var approvalShown = new TaskCompletionSource<McpToolApprovalRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        mcpHost.Gate.ApprovalRequested += req => approvalShown.TrySetResult(req);

        var provider = new ScriptedProvider(req =>
        {
            string lastUser = req.Messages.Last(m => m.Role == ModelRoles.User).Text;
            if (lastUser == "天気調べて")
                return ReplyJson("調べるね", "demo/lookup", """{"q":"tokyo"}""");
            if (lastUser.Contains("[ツールの結果: demo/lookup / ok]", StringComparison.Ordinal))
                return ReplyJson("東京は晴れだよ！");
            if (lastUser == "あと明日の予定も")
                return ReplyJson("明日はゆっくりできるよ！");
            return ReplyJson("了解！");
        });

        using var coordinator = new AgentCoordinator(
            bridge,
            new PermissionManager(),
            personas,
            modelProvider: provider,
            ownsModelProvider: true,
            mcpToolHost: mcpHost);

        var (sys, agent) = InMemoryChannel.CreatePair();
        var host = new AgentCoreHost(new LlmDialogueResponder());
        Task serve = coordinator.ServeChannelAsync(sys);
        Task runAgent = host.RunAsync(agent);

        await WaitUntil(() => coordinator.IsReady && host.AvailableTools.Count == 1, "agent ready with demo/lookup tool");

        var toolInput = new FakeInputBox();
        var toolController = new ChatTurnController(
            sendDialogueAsync: (text, ct) => coordinator.SendUserMessageWithPersonaAsync(text, cancellationToken: ct),
            isAgentReady: () => coordinator.IsReady,
            hasPendingPersonaSwitch: () => coordinator.HasPendingPersonaSwitch,
            strings: ChatStrings.Default,
            currentAgentPersonaId: () => coordinator.CurrentPersonaId);

        toolInput.Text = "天気調べて";
        Task<ChatSubmitOutcome> turnWithTool = toolController.SubmitAsync(toolInput.Text, toolInput.Clear, toolInput.TryRestoreIfEmpty);

        // Approval card appears -> queue a follow-up message while waiting for user approval!
        McpToolApprovalRequest approvalReq = await approvalShown.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(approvalReq.ToolName == "demo/lookup");

        toolInput.Text = "あと明日の予定も";
        ChatSubmitOutcome queuedDuringApproval = await toolController.SubmitAsync(toolInput.Text, toolInput.Clear, toolInput.TryRestoreIfEmpty);
        Check(queuedDuringApproval == ChatSubmitOutcome.Queued);
        Check(toolController.QueuedCount == 1 && toolController.Messages.Count == 2 && toolController.Messages[1].IsQueued);

        // User approves tool -> turn 1 completes with tool output, then queued message is sent and answered!
        Check(mcpHost.Gate.CompleteApproval(approvalReq.RequestId, allowed: true));
        await turnWithTool.WaitAsync(TimeSpan.FromSeconds(5));

        Check(!toolController.IsWaitingForReply && toolController.QueuedCount == 0);
        Check(toolController.Messages.Count == 4);
        Check(toolController.Messages[0].Text == "天気調べて");
        Check(toolController.Messages[1].Text == "あと明日の予定も" && !toolController.Messages[1].IsQueued);
        Check(toolController.Messages[2].Text == "東京は晴れだよ！");
        Check(toolController.Messages[3].Text == "明日はゆっくりできるよ！");

        await sys.DisposeAsync();
        await Task.WhenAll(serve, runAgent).WaitAsync(TimeSpan.FromSeconds(5));
    });
}
