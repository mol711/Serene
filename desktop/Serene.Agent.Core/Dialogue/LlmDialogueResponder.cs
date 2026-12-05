#nullable enable
using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

// LLM-backed IDialogueResponder (A5):
// - Builds system/user/assistant messages[] from persona.json, world state and conversation history.
// - Requests generation via System Core's Model Provider (model.generate).
// - Parses structured JSON into reply, emotion (§5.5) and optional Action Intent (express/idle/sit/work or none).
// - Falls back to raw reply text with no Intent when JSON is broken.
// - Maps emotion.dominant -> facial expression per message-contract §5.5.
public sealed class LlmDialogueResponder : IDialogueResponder
{
    public const string TimeoutEnvironmentVariable = "SERENE_GEMINI_TIMEOUT_MS";
    public const int DefaultMaxHistoryTurns = 20;
    public const double CuriosityNeutralThreshold = 0.4;

    private static readonly string[] AllEmotionComponents =
    {
        EmotionComponents.Joy,
        EmotionComponents.Sadness,
        EmotionComponents.Anger,
        EmotionComponents.Surprise,
        EmotionComponents.Curiosity,
        EmotionComponents.Boredom
    };

    private readonly IModelClient? injectedModelClient;
    private readonly Func<int> timeoutMsResolver;
    private readonly int maxHistoryTurns;
    private readonly Action<string> log;

    public LlmDialogueResponder(
        IModelClient? modelClient = null,
        int? timeoutMs = null,
        int maxHistoryTurns = DefaultMaxHistoryTurns,
        Action<string>? log = null)
    {
        injectedModelClient = modelClient;
        timeoutMsResolver = timeoutMs.HasValue && timeoutMs.Value > 0
            ? () => timeoutMs.Value
            : ResolveTimeoutMsFromEnvironment;
        this.maxHistoryTurns = maxHistoryTurns > 0 ? maxHistoryTurns : DefaultMaxHistoryTurns;
        this.log = log ?? (_ => { });
    }

    public static int ResolveTimeoutMsFromEnvironment()
    {
        string? raw = Environment.GetEnvironmentVariable(TimeoutEnvironmentVariable);
        return int.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed > 0
            ? parsed
            : ModelGeneratePayload.DefaultTimeoutMs;
    }

    public async Task<DialogueDecision> RespondAsync(DialogueRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        IModelClient modelClient = injectedModelClient ?? request.ModelClient
            ?? throw new InvalidOperationException("No IModelClient is available for LlmDialogueResponder.");

        IReadOnlyList<ModelMessage> messages = BuildMessages(request, maxHistoryTurns);
        int timeoutMs = timeoutMsResolver();
        ModelGenerateResultPayload result = await modelClient
            .GenerateAsync(messages, timeoutMs, request.CorrelationId, cancellationToken)
            .ConfigureAwait(false);

        if (result.Error is not null)
            throw new ModelGenerationException(result.Error);

        if (string.IsNullOrWhiteSpace(result.Text))
        {
            throw new ModelGenerationException(new ModelError
            {
                Code = ModelErrorCodes.ProviderError,
                ProviderCode = "empty_response",
                Message = "Model returned an empty response."
            });
        }

        return ParseDecision(result.Text, log);
    }

    public static IReadOnlyList<ModelMessage> BuildMessages(DialogueRequest request, int maxHistoryTurns = DefaultMaxHistoryTurns)
    {
        var messages = new List<ModelMessage>
        {
            new()
            {
                Role = ModelRoles.System,
                Text = BuildSystemPrompt(request.PersonaId, request.Persona, request.WorldState)
            }
        };

        if (request.History is { Count: > 0 })
        {
            int skip = Math.Max(0, request.History.Count - maxHistoryTurns);
            for (int i = skip; i < request.History.Count; i++)
            {
                ConversationEntry entry = request.History[i];
                if (!string.IsNullOrWhiteSpace(entry.UserText))
                {
                    messages.Add(new ModelMessage { Role = ModelRoles.User, Text = entry.UserText });
                }
                if (!string.IsNullOrWhiteSpace(entry.Reply?.Text))
                {
                    messages.Add(new ModelMessage { Role = ModelRoles.Assistant, Text = entry.Reply.Text });
                }
            }
        }

        messages.Add(new ModelMessage
        {
            Role = ModelRoles.User,
            Text = request.UserText
        });

        return messages;
    }

    public static string BuildSystemPrompt(string personaId, PersonaDocument? persona, StatePayload? worldState)
    {
        var sb = new StringBuilder();
        string name = !string.IsNullOrWhiteSpace(persona?.Name) ? persona.Name! : personaId;
        sb.Append("あなたは「").Append(name).AppendLine("」としてユーザーと日本語で会話するデスクトップ常駐パートナーです。");
        if (!string.IsNullOrWhiteSpace(persona?.Description))
        {
            sb.Append("人格: ").AppendLine(persona.Description);
        }
        if (persona?.Traits is { Count: > 0 })
        {
            sb.Append("特性: ");
            sb.AppendLine(string.Join(", ", persona.Traits.Select(kv =>
                $"{kv.Key}={kv.Value.ToString("0.##", CultureInfo.InvariantCulture)}")));
        }

        if (worldState is not null)
        {
            sb.AppendLine();
            sb.AppendLine("現在の部屋・キャラクター状態:");
            if (worldState.Character is CharacterState ch)
            {
                sb.Append("- 行動 (character.action): ").Append(ch.Action ?? "unknown");
                sb.Append(", 表情: ").Append(ch.Expression ?? "unknown");
                if (!string.IsNullOrEmpty(ch.SeatFurnitureId))
                    sb.Append(", 着席中: ").Append(ch.SeatFurnitureId);
                sb.AppendLine();
                if (!string.IsNullOrEmpty(ch.Action) &&
                    !string.Equals(ch.Action, CharacterActions.Idle, StringComparison.Ordinal))
                {
                    sb.AppendLine("- 注意: 現在の character.action は idle ではないため、このターンでは gesture（wave / nod の両方）を実行できません。");
                }
            }
            if (worldState.Furniture is { Count: > 0 })
            {
                var seats = worldState.Furniture
                    .Where(f => f.Capabilities?.Contains(FurnitureCapabilities.Seat, StringComparer.Ordinal) == true)
                    .Select(f => $"{f.FurnitureId}({(f.Occupied ? "使用中" : "空き")})")
                    .ToList();
                if (seats.Count > 0)
                    sb.Append("- 座れる家具: ").AppendLine(string.Join(", ", seats));
            }
        }

        sb.AppendLine();
        sb.AppendLine("応答は必ず指定スキーマの JSON オブジェクト1つだけを返してください:");
        sb.AppendLine("- reply: キャラクターらしい簡潔で自然な返事（空にしない）。");
        sb.AppendLine("- emotion: components (joy, sadness, anger, surprise, curiosity, boredom を各 0.0〜1.0)、dominant (最も強い成分名)、mood (valence: -1.0〜1.0, arousal: 0.0〜1.0)。");
        sb.AppendLine("- intent: キャラクターに行わせたい行動。name は \"express\" / \"idle\" / \"sit\" / \"work\" / \"gesture\" / \"none\" のいずれか。");
        sb.AppendLine("  - 座る依頼や休憩には \"sit\"、作業の依頼には \"work\"、立ち上がる/待機には \"idle\"。furnitureId は指定不要なら省略。");
        sb.AppendLine("  - 手を振る・うなずくときは \"gesture\" を使い、gestureName に \"wave\"（手を振る）または \"nod\"（うなずく）を指定する。");
        sb.AppendLine("  - ただし gesture（wave・nod の両方）は character.action が \"idle\"（立って待機中）のときだけ実行できる。character.action が \"idle\" 以外（sitting・walking・working・gesturing）のときは、決して \"gesture\" を出さず、reply の文章でも手を振る・うなずくなどと約束しないこと。代わりに「今は座っているので、まず立つね」と言って \"idle\" を出すか、言葉と表情（\"express\"）だけで応えること。");
        sb.AppendLine("  - 通常の会話で表情を変えたいときは \"express\"（表情は emotion.dominant から自動で決まる）。動作も表情変更も不要なら \"none\"。");
        return sb.ToString().TrimEnd();
    }

    // Parses structured JSON output from the model. If the JSON is broken, falls back to the raw text and emits no Intent.
    public static DialogueDecision ParseDecision(string rawText, Action<string>? log = null)
    {
        string trimmed = (rawText ?? string.Empty).Trim();
        string candidate = UnwrapCodeFence(trimmed);

        JObject? root = TryParseObject(candidate);
        if (root is null)
        {
            log?.Invoke("Model output was not valid JSON; using raw text without intent.");
            return new DialogueDecision(trimmed, Emotion: null, Intent: null);
        }

        if (root["reply"] is not JValue replyToken || replyToken.Type != JTokenType.String)
        {
            log?.Invoke("Model JSON lacked string 'reply'; using raw text without intent.");
            return new DialogueDecision(trimmed, Emotion: null, Intent: null);
        }

        string replyText = ((string?)replyToken ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(replyText))
        {
            log?.Invoke("Model JSON had empty 'reply'; using raw text without intent.");
            return new DialogueDecision(trimmed, Emotion: null, Intent: null);
        }

        bool emotionMalformed = root.TryGetValue("emotion", out JToken? emotionToken) &&
            emotionToken.Type != JTokenType.Null && emotionToken.Type != JTokenType.Object;
        bool intentMalformed = root.TryGetValue("intent", out JToken? intentToken) &&
            intentToken.Type != JTokenType.Null && intentToken.Type != JTokenType.Object;

        if (emotionMalformed || intentMalformed)
        {
            log?.Invoke("Model JSON had malformed emotion/intent structure; using reply text only without intent.");
            return new DialogueDecision(replyText, Emotion: null, Intent: null);
        }

        Emotion emotion = ParseEmotion(emotionToken as JObject);
        ActionIntent? intent = ParseIntent(intentToken as JObject, emotion);
        return new DialogueDecision(replyText, emotion, intent);
    }

    // message-contract §5.5 mapping from emotion.dominant to facial expression.
    public static string MapDominantToExpression(Emotion? emotion)
    {
        if (emotion is null || string.IsNullOrWhiteSpace(emotion.Dominant))
            return Expressions.Neutral;

        string dominant = emotion.Dominant.Trim().ToLowerInvariant();
        switch (dominant)
        {
            case EmotionComponents.Joy:
                return Expressions.Happy;
            case EmotionComponents.Sadness:
                return Expressions.Sad;
            case EmotionComponents.Anger:
                return Expressions.Angry;
            case EmotionComponents.Surprise:
                return Expressions.Surprised;
            case EmotionComponents.Curiosity:
                double strength = emotion.Components is not null &&
                    emotion.Components.TryGetValue(EmotionComponents.Curiosity, out double value)
                    ? value
                    : 0.0;
                return strength < CuriosityNeutralThreshold ? Expressions.Neutral : Expressions.Happy;
            case EmotionComponents.Boredom:
                return Expressions.Relaxed;
            default:
                return Expressions.Neutral;
        }
    }

    private static Emotion ParseEmotion(JObject? obj)
    {
        var components = new Dictionary<string, double>(StringComparer.Ordinal);
        JObject? compObj = obj?["components"] as JObject;
        foreach (string key in AllEmotionComponents)
        {
            double value = ReadDouble(compObj?[key], 0.0);
            components[key] = Clamp(value, 0.0, 1.0);
        }

        string? rawDominant = obj?["dominant"] is JValue domVal && domVal.Type == JTokenType.String
            ? ((string?)domVal)?.Trim().ToLowerInvariant()
            : null;
        string dominant = rawDominant is not null && Array.IndexOf(AllEmotionComponents, rawDominant) >= 0
            ? rawDominant
            : PickStrongestComponent(components);

        JObject? moodObj = obj?["mood"] as JObject;
        var mood = new Mood
        {
            Valence = Clamp(ReadDouble(moodObj?["valence"], 0.0), -1.0, 1.0),
            Arousal = Clamp(ReadDouble(moodObj?["arousal"], 0.0), 0.0, 1.0)
        };

        return new Emotion
        {
            Components = components,
            Dominant = dominant,
            Mood = mood
        };
    }

    private static ActionIntent? ParseIntent(JObject? obj, Emotion emotion)
    {
        if (obj is null) return null;
        if (obj["name"] is not JValue nameVal || nameVal.Type != JTokenType.String) return null;
        string name = (((string?)nameVal) ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(name) || name == DialogueOutputSchema.NoIntentName) return null;

        switch (name)
        {
            case IntentNames.Express:
                return new ActionIntent
                {
                    Name = IntentNames.Express,
                    Expression = MapDominantToExpression(emotion)
                };
            case IntentNames.Idle:
                return new ActionIntent { Name = IntentNames.Idle };
            case IntentNames.Sit:
                return new ActionIntent
                {
                    Name = IntentNames.Sit,
                    FurnitureId = ReadOptionalNonEmptyString(obj["furnitureId"])
                };
            case IntentNames.Work:
                return new ActionIntent
                {
                    Name = IntentNames.Work,
                    FurnitureId = ReadOptionalNonEmptyString(obj["furnitureId"])
                };
            case IntentNames.Gesture:
                string? gestureName = ReadOptionalNonEmptyString(obj["gestureName"])?.ToLowerInvariant();
                if (!Gestures.IsKnown(gestureName)) return null;
                return new ActionIntent
                {
                    Name = IntentNames.Gesture,
                    GestureName = gestureName
                };
            default:
                return null;
        }
    }

    private static string? ReadOptionalNonEmptyString(JToken? token)
    {
        if (token is not JValue val || val.Type != JTokenType.String) return null;
        string? text = ((string?)val)?.Trim();
        if (string.IsNullOrEmpty(text) || string.Equals(text, "null", StringComparison.OrdinalIgnoreCase))
            return null;
        return text;
    }

    private static string PickStrongestComponent(Dictionary<string, double> components)
    {
        string best = EmotionComponents.Joy;
        double bestValue = -1.0;
        foreach (string key in AllEmotionComponents)
        {
            double value = components[key];
            if (value > bestValue)
            {
                bestValue = value;
                best = key;
            }
        }
        return best;
    }

    private static double ReadDouble(JToken? token, double fallback)
    {
        if (token is null) return fallback;
        if (token.Type is JTokenType.Float or JTokenType.Integer)
        {
            double value = token.Value<double>();
            return double.IsNaN(value) || double.IsInfinity(value) ? fallback : value;
        }
        return fallback;
    }

    private static double Clamp(double value, double min, double max) =>
        value < min ? min : (value > max ? max : value);

    private static JObject? TryParseObject(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text[0] != '{') return null;
        try
        {
            using var reader = new JsonTextReader(new StringReader(text))
            {
                DateParseHandling = DateParseHandling.None,
                MaxDepth = ContractJson.MaxDepth
            };
            JObject obj = JObject.Load(reader);
            if (reader.Read()) return null;
            return obj;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string UnwrapCodeFence(string text)
    {
        if (!text.StartsWith("```", StringComparison.Ordinal)) return text;
        int firstNewline = text.IndexOf('\n');
        if (firstNewline < 0) return text;
        int endFence = text.LastIndexOf("```", StringComparison.Ordinal);
        if (endFence <= firstNewline) return text;
        return text.Substring(firstNewline + 1, endFence - firstNewline - 1).Trim();
    }
}
