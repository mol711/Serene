using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Desktop;
using Serene.Shared.Contract;

// A5 Gemini Model Provider, §5.6 error classification, timeout/cancel, LlmDialogueResponder,
// broken-JSON fallback, §5.5 emotion-to-expression mapping, SERENE_AGENT_DUMMY=1 and key redaction tests.
// Uses mocked HttpMessageHandler only — never performs real network calls.
[SupportedOSPlatform("windows")]
static class GeminiTests
{
    // Obviously synthetic placeholder token that does not resemble any real provider key.
    private const string FakeTestToken = "unit-test-placeholder-token-not-real-000";

    public static (string Name, Func<Task> Run)[] All => new (string, Func<Task>)[]
    {
        ("gemini request format uses Interactions API headers, steps input, response_format and omits temperature/top_p/top_k", RequestFormatAndResponseParsing),
        ("gemini error classification covers every A5 table row including uppercase codes", ErrorClassificationTable),
        ("gemini timeoutMs enforcement, model.cancel and disconnect cancel over Pipe A", TimeoutCancelAndDisconnect),
        ("agent LLM responder builds messages from persona/history, maps §5.5 emotions and falls back on broken JSON", AgentResponderAndBrokenJsonFallback),
        ("end-to-end Pipe A LLM round trip, §5.6 error UI codes and SERENE_AGENT_DUMMY=1 switch", EndToEndPipeALlmErrorsAndDummySwitch),
        ("real Serene.Agent process uses LLM over Pipe A by default when SERENE_AGENT_DUMMY is unset", RealAgentProcessUsesLlmByDefault),
        ("API key never appears in logs, ModelError or exceptions even when echoed by HTTP layer", ApiKeyNeverLeaksToLogsOrErrors),
    };

    static void Check(bool condition, string message = "Assertion failed")
    {
        if (!condition) throw new Exception(message);
    }

    static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 8000)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Timed out waiting for " + what);
            await Task.Delay(25);
        }
    }

    static async Task TemporaryAsync(Func<string, Task> action)
    {
        string parent = Path.GetFullPath(Path.GetTempPath());
        string directory = Path.Combine(parent, "serene-gemini-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { await action(directory); }
        finally
        {
            string resolved = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(resolved) == parent.TrimEnd(Path.DirectorySeparatorChar), "Unexpected cleanup path");
            Directory.Delete(resolved, recursive: true);
        }
    }

    static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, new UTF8Encoding(false), "application/json") };

    static string InteractionsStepsResponse(string modelText, bool includeThought = false)
    {
        var steps = new JArray();
        if (includeThought)
        {
            steps.Add(new JObject
            {
                ["type"] = "thought",
                ["content"] = new JArray { new JObject { ["type"] = "text", ["text"] = "internal thought must be ignored" } }
            });
        }
        steps.Add(new JObject
        {
            ["type"] = "model_output",
            ["content"] = new JArray { new JObject { ["type"] = "text", ["text"] = modelText } }
        });
        return new JObject
        {
            ["id"] = "int_test_001",
            ["status"] = "completed",
            ["steps"] = steps
        }.ToString(Formatting.None);
    }

    static string StructuredReplyJson(string reply, string dominant, double dominantStrength, string intentName, string furnitureId = null)
    {
        var components = new JObject
        {
            [EmotionComponents.Joy] = 0.1,
            [EmotionComponents.Sadness] = 0.0,
            [EmotionComponents.Anger] = 0.0,
            [EmotionComponents.Surprise] = 0.0,
            [EmotionComponents.Curiosity] = 0.1,
            [EmotionComponents.Boredom] = 0.0
        };
        components[dominant] = dominantStrength;

        var intent = new JObject { ["name"] = intentName };
        if (furnitureId != null) intent["furnitureId"] = furnitureId;

        return new JObject
        {
            ["reply"] = reply,
            ["emotion"] = new JObject
            {
                ["components"] = components,
                ["dominant"] = dominant,
                ["mood"] = new JObject { ["valence"] = 0.5, ["arousal"] = 0.4 }
            },
            ["intent"] = intent
        }.ToString(Formatting.None);
    }

    sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>> handler;
        public int CallCount;

        public StubHttpHandler(Func<HttpRequestMessage, string, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            this.handler = handler;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref CallCount);
            string body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : string.Empty;
            return await handler(request, body, cancellationToken);
        }
    }

    sealed class MinimalRuntimeBridge : IRuntimeCommandBridge
    {
        public bool Connected { get; set; } = true;
        public StatePayload State { get; set; } = new()
        {
            Character = new CharacterState
            {
                Action = CharacterActions.Idle,
                Expression = Expressions.Neutral,
                ControlledBy = ControlledBy.None,
                ModelId = "sendagaya-shino",
                ObservedAt = 100
            },
            Room = new RoomState { Id = "cozy", ObservedAt = 100 },
            Furniture = new List<FurnitureState>
            {
                new() { FurnitureId = "chair-01", Capabilities = new List<string> { FurnitureCapabilities.Seat }, Occupied = false, ObservedAt = 100 }
            }
        };
        public readonly ConcurrentQueue<(string Verb, CharacterCommandArgs Args)> Commands = new();

        public bool IsConnected => Connected;
        public event Action<bool> ConnectionChanged { add { } remove { } }
        public event Action<StatePayload> StateSnapshotReceived { add { } remove { } }
        public event Action<StatePayload> StateChangedReceived { add { } remove { } }
        public event Action<CommandResultPayload> CommandResultReceived;

        public Task<CommandResultPayload> SendCommandAsync(string verb, CharacterCommandArgs args, string decisionId = null,
            string correlationId = null, CancellationToken cancellationToken = default, string commandId = null)
        {
            string id = commandId ?? Envelope.NewId();
            Commands.Enqueue((verb, args));
            var accepted = new CommandResultPayload { CommandId = id, Status = ResultStatus.Accepted, FurnitureId = args?.FurnitureId };
            var completed = new CommandResultPayload { CommandId = id, Status = ResultStatus.Completed, FurnitureId = args?.FurnitureId };
            CommandResultReceived?.Invoke(accepted);
            CommandResultReceived?.Invoke(completed);
            return Task.FromResult(accepted);
        }

        public Task<bool> SendAgentStoppedAsync(CancellationToken cancellationToken = default) => Task.FromResult(Connected);
    }

    sealed class FakeModelClient : IModelClient
    {
        public IReadOnlyList<ModelMessage> LastMessages { get; private set; }
        public int LastTimeoutMs { get; private set; }
        public ModelGenerateResultPayload NextResult { get; set; }

        public Task<ModelGenerateResultPayload> GenerateAsync(IReadOnlyList<ModelMessage> messages, int timeoutMs,
            string correlationId = null, CancellationToken cancellationToken = default)
        {
            LastMessages = messages;
            LastTimeoutMs = timeoutMs;
            return Task.FromResult(NextResult);
        }
    }

    static async Task RequestFormatAndResponseParsing()
    {
        Uri capturedUri = null;
        string capturedKeyHeader = null;
        string capturedRevision = null;
        string capturedContentType = null;
        JObject capturedBody = null;

        string expectedOutput = StructuredReplyJson("こんにちは！", EmotionComponents.Joy, 0.8, IntentNames.Express);

        using var handler = new StubHttpHandler((req, body, _) =>
        {
            capturedUri = req.RequestUri;
            capturedKeyHeader = req.Headers.TryGetValues(GeminiModelProvider.ApiKeyHeaderName, out var keys) ? keys.Single() : null;
            capturedRevision = req.Headers.TryGetValues(GeminiModelProvider.ApiRevisionHeaderName, out var revs) ? revs.Single() : null;
            capturedContentType = req.Content?.Headers.ContentType?.MediaType;
            capturedBody = JObject.Parse(body);
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, InteractionsStepsResponse(expectedOutput, includeThought: true)));
        });

        // Default model check
        string prevModel = Environment.GetEnvironmentVariable(GeminiModelProvider.ModelEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(GeminiModelProvider.ModelEnvironmentVariable, null);
            Check(GeminiModelProvider.ResolveModelFromEnvironment() == GeminiModelProvider.DefaultModel);

            using var provider = new GeminiModelProvider(
                messageHandler: handler,
                apiKeyProvider: () => FakeTestToken);

            var payload = new ModelGeneratePayload
            {
                Messages = new List<ModelMessage>
                {
                    new() { Role = ModelRoles.System, Text = "システム指示" },
                    new() { Role = ModelRoles.User, Text = "前の発言" },
                    new() { Role = ModelRoles.Assistant, Text = "前の返事" },
                    new() { Role = ModelRoles.User, Text = "今の発言" }
                },
                TimeoutMs = 5000
            };

            ModelGenerateResultPayload result = await provider.GenerateAsync(payload);
            Check(result.Error == null && result.Text == expectedOutput, "Thought step must be ignored and model_output text returned");
            Check(capturedUri?.ToString() == GeminiModelProvider.DefaultEndpointUrl, "Must POST to Interactions API endpoint");
            Check(!capturedUri.ToString().Contains("key=", StringComparison.OrdinalIgnoreCase), "API key must never be in query string");
            Check(capturedKeyHeader == FakeTestToken, "x-goog-api-key header must carry API key");
            Check(capturedRevision == GeminiModelProvider.ApiRevisionValue, "Api-Revision must be 2026-05-20");
            Check(capturedContentType == "application/json");
            Check((string)capturedBody["model"] == "gemini-3.5-flash-lite");
            Check((bool)capturedBody["store"] == false);
            Check((string)capturedBody["system_instruction"] == "システム指示");

            JArray input = (JArray)capturedBody["input"];
            Check(input.Count == 3);
            Check((string)input[0]["type"] == "user_input" && (string)input[0]["content"][0]["text"] == "前の発言");
            Check((string)input[1]["type"] == "model_output" && (string)input[1]["content"][0]["text"] == "前の返事");
            Check((string)input[2]["type"] == "user_input" && (string)input[2]["content"][0]["text"] == "今の発言");

            JObject rf = (JObject)capturedBody["response_format"];
            Check((string)rf["type"] == "text" && (string)rf["mime_type"] == "application/json" && rf["schema"] is JObject);

            // A5: 3.6+ ignores temperature/top_p/top_k and will return 400 -> must NOT be sent.
            string rawJson = capturedBody.ToString(Formatting.None);
            Check(!rawJson.Contains("temperature", StringComparison.OrdinalIgnoreCase));
            Check(!rawJson.Contains("top_p", StringComparison.OrdinalIgnoreCase));
            Check(!rawJson.Contains("top_k", StringComparison.OrdinalIgnoreCase));

            // SERENE_GEMINI_MODEL override check
            Environment.SetEnvironmentVariable(GeminiModelProvider.ModelEnvironmentVariable, "gemini-3.1-flash-lite");
            Check(GeminiModelProvider.ResolveModelFromEnvironment() == "gemini-3.1-flash-lite");
            await provider.GenerateAsync(payload);
            Check((string)capturedBody["model"] == "gemini-3.1-flash-lite");
        }
        finally
        {
            Environment.SetEnvironmentVariable(GeminiModelProvider.ModelEnvironmentVariable, prevModel);
        }
    }

    static async Task ErrorClassificationTable()
    {
        var sampleRequest = new ModelGeneratePayload
        {
            Messages = new List<ModelMessage> { new() { Role = ModelRoles.User, Text = "hello" } },
            TimeoutMs = 5000
        };

        // 1. Missing API key -> auth_failed BEFORE sending any HTTP request.
        using (var noCallHandler = new StubHttpHandler((_, _, _) => throw new Exception("HTTP must not be called when key is missing")))
        {
            foreach (string missing in new[] { null, "", "   " })
            {
                using var provider = new GeminiModelProvider(messageHandler: noCallHandler, apiKeyProvider: () => missing);
                ModelGenerateResultPayload res = await provider.GenerateAsync(sampleRequest);
                Check(res.Text == null && res.Error != null);
                Check(res.Error.Code == ModelErrorCodes.AuthFailed, "Missing key must classify as auth_failed");
                Check(noCallHandler.CallCount == 0, "Missing key must fail before HTTP send");
            }
        }

        // 2. Every HTTP status + error.code row from A5 table (including uppercase error.code variants).
        var cases = new (int Status, string ErrorCode, string ExpectedCode, string ExpectedProviderCode)[]
        {
            (401, "authentication", ModelErrorCodes.AuthFailed, "401 authentication"),
            (401, "AUTHENTICATION", ModelErrorCodes.AuthFailed, "401 AUTHENTICATION"),
            (403, "permission_denied", ModelErrorCodes.AuthFailed, "403 permission_denied"),
            (403, "PERMISSION_DENIED", ModelErrorCodes.AuthFailed, "403 PERMISSION_DENIED"),
            (429, "quota_exceeded", ModelErrorCodes.QuotaExceeded, "429 quota_exceeded"),
            (429, "QUOTA_EXCEEDED", ModelErrorCodes.QuotaExceeded, "429 QUOTA_EXCEEDED"),
            (402, "payment_required", ModelErrorCodes.QuotaExceeded, "402 payment_required"),
            (429, "rate_limit_exceeded", ModelErrorCodes.RateLimited, "429 rate_limit_exceeded"),
            (429, "too_many_requests", ModelErrorCodes.RateLimited, "429 too_many_requests"),
            (429, "RESOURCE_EXHAUSTED", ModelErrorCodes.RateLimited, "429 RESOURCE_EXHAUSTED"),
            (429, "some_other_429", ModelErrorCodes.RateLimited, "429 some_other_429"),
            (400, "safety", ModelErrorCodes.BlockedBySafety, "400 safety"),
            (400, "jailbreak", ModelErrorCodes.BlockedBySafety, "400 jailbreak"),
            (400, "prohibited_content", ModelErrorCodes.BlockedBySafety, "400 prohibited_content"),
            (400, "blocklist", ModelErrorCodes.BlockedBySafety, "400 blocklist"),
            (400, "SAFETY", ModelErrorCodes.BlockedBySafety, "400 SAFETY"),
            (504, "deadline_exceeded", ModelErrorCodes.Timeout, "504 deadline_exceeded"),
            (504, "DEADLINE_EXCEEDED", ModelErrorCodes.Timeout, "504 DEADLINE_EXCEEDED"),
            (499, "cancelled", ModelErrorCodes.Cancelled, "499 cancelled"),
            (499, "CANCELLED", ModelErrorCodes.Cancelled, "499 CANCELLED"),
            (400, "invalid_request", ModelErrorCodes.ProviderError, "400 invalid_request"),
            (404, "model_not_found", ModelErrorCodes.ProviderError, "404 model_not_found"),
            (500, "api_error", ModelErrorCodes.ProviderError, "500 api_error"),
            (503, "service_unavailable", ModelErrorCodes.ProviderError, "503 service_unavailable"),
        };

        foreach (var c in cases)
        {
            string body = new JObject
            {
                ["error"] = new JObject
                {
                    ["code"] = c.ErrorCode,
                    ["message"] = "simulated error: " + c.ErrorCode
                }
            }.ToString(Formatting.None);

            using var handler = new StubHttpHandler((_, _, _) =>
                Task.FromResult(JsonResponse((HttpStatusCode)c.Status, body)));
            using var provider = new GeminiModelProvider(messageHandler: handler, apiKeyProvider: () => FakeTestToken);

            ModelGenerateResultPayload res = await provider.GenerateAsync(sampleRequest);
            Check(res.Error != null, $"Expected error for {c.Status} {c.ErrorCode}");
            Check(res.Error.Code == c.ExpectedCode, $"{c.Status} {c.ErrorCode}: expected {c.ExpectedCode}, got {res.Error.Code}");
            Check(res.Error.ProviderCode == c.ExpectedProviderCode, $"{c.Status} {c.ErrorCode}: expected providerCode '{c.ExpectedProviderCode}', got '{res.Error.ProviderCode}'");
            Check(!string.IsNullOrWhiteSpace(res.Error.Message));
        }

        // 3. Non-JSON 502 error body -> provider_error with status-only providerCode.
        using (var htmlHandler = new StubHttpHandler((_, _, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                Content = new StringContent("<html>Bad Gateway</html>", Encoding.UTF8, "text/html")
            })))
        using (var provider = new GeminiModelProvider(messageHandler: htmlHandler, apiKeyProvider: () => FakeTestToken))
        {
            ModelGenerateResultPayload res = await provider.GenerateAsync(sampleRequest);
            Check(res.Error?.Code == ModelErrorCodes.ProviderError && res.Error.ProviderCode == "502");
        }

        // 4. HttpRequestException with no response (DNS/connection failure) -> network.
        using (var netHandler = new StubHttpHandler((_, _, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("No such host is known."))))
        using (var provider = new GeminiModelProvider(messageHandler: netHandler, apiKeyProvider: () => FakeTestToken))
        {
            ModelGenerateResultPayload res = await provider.GenerateAsync(sampleRequest);
            Check(res.Error?.Code == ModelErrorCodes.Network, $"Expected network, got {res.Error?.Code}");
        }
    }

    static Task TimeoutCancelAndDisconnect() => TemporaryAsync(async dir =>
    {
        // 1. Timeout when HTTP response exceeds timeoutMs.
        using (var slowHandler = new StubHttpHandler(async (_, _, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return JsonResponse(HttpStatusCode.OK, InteractionsStepsResponse("{}"));
        }))
        using (var provider = new GeminiModelProvider(messageHandler: slowHandler, apiKeyProvider: () => FakeTestToken))
        {
            ModelGenerateResultPayload res = await provider.GenerateAsync(new ModelGeneratePayload
            {
                Messages = new List<ModelMessage> { new() { Role = ModelRoles.User, Text = "slow" } },
                TimeoutMs = 80
            });
            Check(res.Error?.Code == ModelErrorCodes.Timeout, $"Expected timeout, got {res.Error?.Code}");
        }

        // 2. model.cancel over Pipe A aborts the in-flight HTTP request and returns model.generate.result(cancelled).
        var httpStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var httpCancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using (var cancelHandler = new StubHttpHandler(async (_, _, ct) =>
        {
            httpStarted.TrySetResult(true);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
            catch (OperationCanceledException)
            {
                httpCancelled.TrySetResult(true);
                throw;
            }
            return JsonResponse(HttpStatusCode.OK, InteractionsStepsResponse("{}"));
        }))
        using (var provider = new GeminiModelProvider(messageHandler: cancelHandler, apiKeyProvider: () => FakeTestToken))
        using (var coordinator = new AgentCoordinator(new MinimalRuntimeBridge(), new PermissionManager(), new PersonaStore(dir), modelProvider: provider))
        {
            var (sys, agent) = InMemoryChannel.CreatePair();
            Task serve = coordinator.ServeChannelAsync(sys);
            Task agentRead = agent.RunAsync(async e =>
            {
                if (e.Type == MessageTypes.SessionStart)
                    await agent.RespondAsync(e, MessageTypes.SessionStartAck, new SessionStartAckPayload { PersonaId = "shino" });
            });

            await agent.RequestAsync(MessageTypes.Hello, new HelloPayload { Role = PeerRoles.Agent, ContractVersion = ContractVersion.Current }, TimeSpan.FromSeconds(5));
            await WaitUntil(() => coordinator.IsReady, "coordinator ready for cancel test");

            Envelope genReq = agent.Create(MessageKind.Request, MessageTypes.ModelGenerate, new ModelGeneratePayload
            {
                Messages = new List<ModelMessage> { new() { Role = ModelRoles.User, Text = "cancel me" } },
                TimeoutMs = 15000
            }, "corr-cancel");

            Task<Envelope> genTask = agent.SendRequestAsync(genReq, TimeSpan.FromSeconds(5));
            await httpStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            await agent.SendAsync(MessageKind.Command, MessageTypes.ModelCancel, new ModelCancelPayload { TargetId = genReq.Id }, "corr-cancel");

            Envelope resultEnv = await genTask.WaitAsync(TimeSpan.FromSeconds(5));
            await httpCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(resultEnv.Type == MessageTypes.ModelGenerateResult);
            ModelGenerateResultPayload resultPayload = resultEnv.ReadPayload<ModelGenerateResultPayload>();
            Check(resultPayload.Error?.Code == ModelErrorCodes.Cancelled, $"Expected cancelled, got {resultPayload.Error?.Code}");

            await sys.DisposeAsync();
            await Task.WhenAll(serve, agentRead).WaitAsync(TimeSpan.FromSeconds(5));
        }

        // 3. Pipe A disconnect cancels in-flight HTTP generation (message-contract §8).
        var startedOnDisconnect = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledOnDisconnect = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using (var disconnectHandler = new StubHttpHandler(async (_, _, ct) =>
        {
            startedOnDisconnect.TrySetResult(true);
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); }
            catch (OperationCanceledException)
            {
                cancelledOnDisconnect.TrySetResult(true);
                throw;
            }
            return JsonResponse(HttpStatusCode.OK, InteractionsStepsResponse("{}"));
        }))
        using (var provider = new GeminiModelProvider(messageHandler: disconnectHandler, apiKeyProvider: () => FakeTestToken))
        using (var coordinator = new AgentCoordinator(new MinimalRuntimeBridge(), new PermissionManager(), new PersonaStore(dir), modelProvider: provider))
        {
            var (sys, agent) = InMemoryChannel.CreatePair();
            Task serve = coordinator.ServeChannelAsync(sys);
            Task agentRead = agent.RunAsync(async e =>
            {
                if (e.Type == MessageTypes.SessionStart)
                    await agent.RespondAsync(e, MessageTypes.SessionStartAck, new SessionStartAckPayload { PersonaId = "shino" });
            });

            await agent.RequestAsync(MessageTypes.Hello, new HelloPayload { Role = PeerRoles.Agent, ContractVersion = ContractVersion.Current }, TimeSpan.FromSeconds(5));
            await WaitUntil(() => coordinator.IsReady, "coordinator ready for disconnect test");

            await agent.SendAsync(MessageKind.Request, MessageTypes.ModelGenerate, new ModelGeneratePayload
            {
                Messages = new List<ModelMessage> { new() { Role = ModelRoles.User, Text = "drop mid-flight" } },
                TimeoutMs = 15000
            });
            await startedOnDisconnect.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Simulate Agent Core crashing.
            await agent.DisposeAsync();
            await cancelledOnDisconnect.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.WhenAll(serve, agentRead).WaitAsync(TimeSpan.FromSeconds(5));
        }
    });

    static async Task AgentResponderAndBrokenJsonFallback()
    {
        var fakeModel = new FakeModelClient
        {
            NextResult = new ModelGenerateResultPayload
            {
                Text = StructuredReplyJson("わかりました、座りますね。", EmotionComponents.Joy, 0.85, IntentNames.Sit, "chair-01")
            }
        };
        var responder = new LlmDialogueResponder(fakeModel, timeoutMs: 12345);

        var persona = new PersonaDocument
        {
            PersonaId = "shino",
            Name = "シノ",
            Description = "穏やかなパートナー",
            Traits = new Dictionary<string, double> { ["friendliness"] = 0.8 }
        };
        var history = new List<ConversationEntry>
        {
            new()
            {
                MessageId = "m-1",
                ConversationId = "main",
                UserText = "おはよう",
                Reply = new DialogueReplyPayload { ConversationId = "main", Text = "おはようございます！" },
                Timestamp = 100
            }
        };
        var state = new StatePayload
        {
            Character = new CharacterState { Action = CharacterActions.Idle, Expression = Expressions.Neutral, ObservedAt = 100 },
            Furniture = new List<FurnitureState>
            {
                new() { FurnitureId = "chair-01", Capabilities = new List<string> { FurnitureCapabilities.Seat }, Occupied = false, ObservedAt = 100 }
            }
        };

        DialogueDecision decision = await responder.RespondAsync(new DialogueRequest("shino", persona, "main", "少し座ろうか", state, history));
        Check(fakeModel.LastTimeoutMs == 12345);
        Check(fakeModel.LastMessages.Count == 4);
        Check(fakeModel.LastMessages[0].Role == ModelRoles.System && fakeModel.LastMessages[0].Text.Contains("シノ") && fakeModel.LastMessages[0].Text.Contains("chair-01"));
        Check(fakeModel.LastMessages[1].Role == ModelRoles.User && fakeModel.LastMessages[1].Text == "おはよう");
        Check(fakeModel.LastMessages[2].Role == ModelRoles.Assistant && fakeModel.LastMessages[2].Text == "おはようございます！");
        Check(fakeModel.LastMessages[3].Role == ModelRoles.User && fakeModel.LastMessages[3].Text == "少し座ろうか");

        Check(decision.ReplyText == "わかりました、座りますね。");
        Check(decision.Emotion?.Dominant == EmotionComponents.Joy);
        Check(decision.Intent is { Name: IntentNames.Sit, FurnitureId: "chair-01" });

        // Verify all 6 §5.5 dominant -> expression mappings (including curiosity strong vs weak).
        var emotionCases = new (string Dominant, double Strength, string ExpectedExpression)[]
        {
            (EmotionComponents.Joy, 0.8, Expressions.Happy),
            (EmotionComponents.Sadness, 0.7, Expressions.Sad),
            (EmotionComponents.Anger, 0.6, Expressions.Angry),
            (EmotionComponents.Surprise, 0.9, Expressions.Surprised),
            (EmotionComponents.Curiosity, 0.7, Expressions.Happy),
            (EmotionComponents.Curiosity, 0.2, Expressions.Neutral),
            (EmotionComponents.Boredom, 0.6, Expressions.Relaxed),
        };
        foreach (var ec in emotionCases)
        {
            string json = StructuredReplyJson("返事", ec.Dominant, ec.Strength, IntentNames.Express);
            DialogueDecision d = LlmDialogueResponder.ParseDecision(json);
            Check(d.Intent is { Name: IntentNames.Express } && d.Intent.Expression == ec.ExpectedExpression,
                $"dominant={ec.Dominant}({ec.Strength}): expected {ec.ExpectedExpression}, got {d.Intent?.Expression}");
        }

        // intent.name == "none" -> no Intent.
        DialogueDecision noneIntent = LlmDialogueResponder.ParseDecision(
            StructuredReplyJson("ただの返事", EmotionComponents.Joy, 0.5, DialogueOutputSchema.NoIntentName));
        Check(noneIntent.ReplyText == "ただの返事" && noneIntent.Intent == null);

        // Broken JSON cases -> use reply text only, emit NO Intent.
        foreach (string broken in new[]
        {
            "これはJSONではない普通の返事です。",
            "{\"reply\": \"途中で切れたJSON",
            "[\"not\", \"an\", \"object\"]",
            "{\"other\": \"no reply field\"}",
        })
        {
            DialogueDecision fallback = LlmDialogueResponder.ParseDecision(broken);
            Check(fallback.ReplyText == broken.Trim(), "Broken JSON must keep raw text");
            Check(fallback.Intent == null, "Broken JSON must not emit Intent");
        }

        DialogueDecision malformedSub = LlmDialogueResponder.ParseDecision("{\"reply\":\"返事だけ使う\",\"emotion\":\"broken\",\"intent\":123}");
        Check(malformedSub.ReplyText == "返事だけ使う" && malformedSub.Intent == null && malformedSub.Emotion == null);
    }

    static Task EndToEndPipeALlmErrorsAndDummySwitch() => TemporaryAsync(async dir =>
    {
        var bridge = new MinimalRuntimeBridge();
        var personas = new PersonaStore(dir);

        // 1. Successful LLM round trip over Pipe A (in-memory) -> dialogue.reply + express Intent -> Unity command.
        string happyJson = StructuredReplyJson("こんにちは！今日もいい一日にしましょうね。", EmotionComponents.Joy, 0.9, IntentNames.Express);
        using (var okHandler = new StubHttpHandler((_, _, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, InteractionsStepsResponse(happyJson)))))
        using (var provider = new GeminiModelProvider(messageHandler: okHandler, apiKeyProvider: () => FakeTestToken))
        using (var coordinator = new AgentCoordinator(bridge, new PermissionManager(), personas, modelProvider: provider))
        await using (var runtime = new AgentRuntime(coordinator, inProcess: true, responderFactory: () => new LlmDialogueResponder()))
        {
            runtime.Start();
            await WaitUntil(() => runtime.IsReady, "LLM runtime ready");

            DialogueReplyPayload reply = await runtime.SendUserMessageAsync("こんにちは！");
            Check(reply.Text == "こんにちは！今日もいい一日にしましょうね。");
            Check(reply.Emotion?.Dominant == EmotionComponents.Joy);
            await WaitUntil(() => bridge.Commands.Any(c => c.Verb == CommandVerbs.ExpressionSet && c.Args.Expression == Expressions.Happy),
                "express happy dispatched from LLM emotion");
            Check(okHandler.CallCount == 1);
        }
        Check(personas.LoadConversationDisplayCopy().Count == 1, "Successful turn must be saved");

        // 2. Failure cases: auth_failed (missing key), network, timeout -> ContractErrorException with exact §5.6 code,
        //    formatted UI text includes classification, and failed turns are NOT saved to conversations.json.
        async Task VerifyFailureAsync(string expectedCode, HttpMessageHandler handler, string apiKey, int timeoutMs = 5000)
        {
            using var provider = new GeminiModelProvider(messageHandler: handler, apiKeyProvider: () => apiKey);
            using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), personas, modelProvider: provider);
            await using var runtime = new AgentRuntime(coordinator, inProcess: true,
                responderFactory: () => new LlmDialogueResponder(timeoutMs: timeoutMs));

            runtime.Start();
            await WaitUntil(() => runtime.IsReady, "failure runtime ready: " + expectedCode);

            ContractErrorException caught = null;
            try
            {
                await runtime.SendUserMessageAsync("失敗テスト");
            }
            catch (ContractErrorException ex)
            {
                caught = ex;
            }
            Check(caught != null, $"Expected ContractErrorException for {expectedCode}");
            Check(caught.Error?.Code == expectedCode, $"Expected code '{expectedCode}', got '{caught.Error?.Code}'");
            string uiText = DialogueErrorFormatter.Format(caught.Error);
            Check(uiText != null && uiText.Contains(expectedCode, StringComparison.Ordinal),
                $"UI text must display classification '{expectedCode}', got '{uiText}'");
        }

        using (var unused = new StubHttpHandler((_, _, _) => throw new Exception("must not call")))
            await VerifyFailureAsync(ModelErrorCodes.AuthFailed, unused, apiKey: null);

        using (var netFail = new StubHttpHandler((_, _, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("Connection refused"))))
            await VerifyFailureAsync(ModelErrorCodes.Network, netFail, apiKey: FakeTestToken);

        using (var slowFail = new StubHttpHandler(async (_, _, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return JsonResponse(HttpStatusCode.OK, InteractionsStepsResponse(happyJson));
        }))
            await VerifyFailureAsync(ModelErrorCodes.Timeout, slowFail, apiKey: FakeTestToken, timeoutMs: 80);

        // Failed turns must NOT have been appended to conversations.json (still 1 entry from the successful turn).
        Check(personas.LoadConversationDisplayCopy().Count == 1, "Failed turns must not be saved to history");

        // Verify DialogueErrorFormatter covers all 8 §5.6 codes (cancelled returns null per §5.6).
        foreach (string code in new[]
        {
            ModelErrorCodes.AuthFailed, ModelErrorCodes.QuotaExceeded, ModelErrorCodes.RateLimited,
            ModelErrorCodes.BlockedBySafety, ModelErrorCodes.Timeout, ModelErrorCodes.Network, ModelErrorCodes.ProviderError
        })
        {
            string formatted = DialogueErrorFormatter.Format(new ErrorPayload { Code = code, Message = "detail" });
            Check(!string.IsNullOrEmpty(formatted) && formatted.Contains(code, StringComparison.Ordinal), "Formatter missed " + code);
        }
        Check(DialogueErrorFormatter.Format(new ErrorPayload { Code = ModelErrorCodes.Cancelled }) == null, "cancelled must not be displayed");

        // 3. SERENE_AGENT_DUMMY=1 switches DialogueResponderFactory back to DummyDialogueResponder without calling Model Provider.
        string prevDummy = Environment.GetEnvironmentVariable(DialogueResponderFactory.DummyEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(DialogueResponderFactory.DummyEnvironmentVariable, "1");
            Check(DialogueResponderFactory.IsDummyModeEnabled());
            Check(DialogueResponderFactory.CreateFromEnvironment() is DummyDialogueResponder);

            using var mustNotCall = new StubHttpHandler((_, _, _) => throw new Exception("Dummy mode must not call HTTP"));
            using var provider = new GeminiModelProvider(messageHandler: mustNotCall, apiKeyProvider: () => null);
            using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), personas, modelProvider: provider);
            await using var runtime = new AgentRuntime(coordinator, inProcess: true);

            runtime.Start();
            await WaitUntil(() => runtime.IsReady, "dummy runtime ready");
            DialogueReplyPayload dummyReply = await runtime.SendUserMessageAsync("座って");
            Check(dummyReply.Text.Contains("ダミー", StringComparison.Ordinal));
            Check(mustNotCall.CallCount == 0);

            Environment.SetEnvironmentVariable(DialogueResponderFactory.DummyEnvironmentVariable, null);
            Check(!DialogueResponderFactory.IsDummyModeEnabled());
            Check(DialogueResponderFactory.CreateFromEnvironment() is LlmDialogueResponder);
        }
        finally
        {
            Environment.SetEnvironmentVariable(DialogueResponderFactory.DummyEnvironmentVariable, prevDummy);
        }
    });

    static Task RealAgentProcessUsesLlmByDefault() => TemporaryAsync(async dir =>
    {
        string agentExe = AgentRuntime.ResolveDefaultAgentExecutable();
        Check(File.Exists(agentExe), "Serene.Agent.exe must exist: " + agentExe);

        string sitJson = StructuredReplyJson("はい、椅子に座りますね。", EmotionComponents.Joy, 0.8, IntentNames.Sit);
        var bridge = new MinimalRuntimeBridge();
        var personas = new PersonaStore(dir);

        string prevDummy = Environment.GetEnvironmentVariable(DialogueResponderFactory.DummyEnvironmentVariable);
        Environment.SetEnvironmentVariable(DialogueResponderFactory.DummyEnvironmentVariable, null);
        try
        {
            using var handler = new StubHttpHandler((_, _, _) =>
                Task.FromResult(JsonResponse(HttpStatusCode.OK, InteractionsStepsResponse(sitJson))));
            using var provider = new GeminiModelProvider(messageHandler: handler, apiKeyProvider: () => FakeTestToken);
            using var coordinator = new AgentCoordinator(bridge, new PermissionManager(), personas, modelProvider: provider);
            var runtime = new AgentRuntime(coordinator, inProcess: false, agentExecutablePath: agentExe);
            try
            {
                runtime.Start();
                await WaitUntil(() => runtime.IsReady, "real Serene.Agent LLM mode ready", 10000);

                DialogueReplyPayload reply = await runtime.SendUserMessageAsync("ちょっと座って休もう");
                Check(reply.Text == "はい、椅子に座りますね。");
                Check(handler.CallCount == 1, "Real Serene.Agent.exe must invoke System Core's model.generate over Pipe A");
                await WaitUntil(() => bridge.Commands.Any(c => c.Verb == CommandVerbs.ActionSitAt), "sit dispatched from real Agent LLM");
            }
            finally
            {
                runtime.Shutdown(TimeSpan.FromSeconds(3));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(DialogueResponderFactory.DummyEnvironmentVariable, prevDummy);
        }
    });

    static Task ApiKeyNeverLeaksToLogsOrErrors() => TemporaryAsync(async dir =>
    {
        // Unique marker inside our fake key so we catch even partial/prefix leaks.
        const string leakMarker = "secret-marker-73915";
        const string fakeKey = "test-only-" + leakMarker + "-placeholder";

        var logs = new ConcurrentQueue<string>();
        var bridge = new MinimalRuntimeBridge();
        var personas = new PersonaStore(dir);

        // Case A: HTTP 401 response body echoes the API key.
        string echoedErrorBody = new JObject
        {
            ["error"] = new JObject
            {
                ["code"] = "authentication",
                ["message"] = $"Invalid credential '{fakeKey}' provided."
            }
        }.ToString(Formatting.None);

        using (var echoHandler = new StubHttpHandler((_, _, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.Unauthorized, echoedErrorBody))))
        using (var provider = new GeminiModelProvider(messageHandler: echoHandler, apiKeyProvider: () => fakeKey, log: logs.Enqueue))
        using (var coordinator = new AgentCoordinator(bridge, new PermissionManager(), personas, log: logs.Enqueue, modelProvider: provider))
        await using (var runtime = new AgentRuntime(coordinator, inProcess: true,
            responderFactory: () => new LlmDialogueResponder(log: logs.Enqueue), log: logs.Enqueue))
        {
            runtime.Start();
            await WaitUntil(() => runtime.IsReady, "leak test A ready");

            ContractErrorException caught = null;
            try { await runtime.SendUserMessageAsync("キー漏えい確認A"); }
            catch (ContractErrorException ex) { caught = ex; }

            Check(caught?.Error?.Code == ModelErrorCodes.AuthFailed);
            Check(!caught.Message.Contains(leakMarker, StringComparison.Ordinal), "Exception message leaked API key");
            Check(!(caught.Error.Message ?? string.Empty).Contains(leakMarker, StringComparison.Ordinal), "ErrorPayload.Message leaked API key");
        }

        // Case B: HttpRequestException message contains the API key.
        using (var exHandler = new StubHttpHandler((_, _, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException($"Transport error with {fakeKey}"))))
        using (var provider = new GeminiModelProvider(messageHandler: exHandler, apiKeyProvider: () => fakeKey, log: logs.Enqueue))
        {
            ModelGenerateResultPayload res = await provider.GenerateAsync(new ModelGeneratePayload
            {
                Messages = new List<ModelMessage> { new() { Role = ModelRoles.User, Text = "キー漏えい確認B" } },
                TimeoutMs = 5000
            });
            Check(res.Error?.Code == ModelErrorCodes.Network);
            Check(!(res.Error.Message ?? string.Empty).Contains(leakMarker, StringComparison.Ordinal), "ModelError.Message leaked API key");
            Check(!(res.Error.ProviderCode ?? string.Empty).Contains(leakMarker, StringComparison.Ordinal), "ModelError.ProviderCode leaked API key");
        }

        foreach (string line in logs)
        {
            Check(!line.Contains(fakeKey, StringComparison.Ordinal) && !line.Contains(leakMarker, StringComparison.Ordinal),
                "Log line leaked API key: " + line);
        }
    });
}
