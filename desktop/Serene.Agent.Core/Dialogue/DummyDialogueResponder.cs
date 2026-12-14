#nullable enable
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

// Deterministic A4/B3 dummy responder (replaced by LLM in A5).
// Rules:
//   - contains "手を振" -> gesture (wave)
//   - contains "うなず" -> gesture (nod)
//   - contains "座" -> sit
//   - contains "仕事" or "作業" -> work
//   - contains "立" -> idle
//   - otherwise -> express (happy)
public sealed class DummyDialogueResponder : IDialogueResponder
{
    public Task<DialogueDecision> RespondAsync(DialogueRequest request, CancellationToken cancellationToken = default)
    {
        string text = request.UserText ?? string.Empty;
        DialogueDecision decision;

        if (text.StartsWith("[作業の結果", StringComparison.Ordinal))
        {
            decision = new DialogueDecision(
                ReplyText: "（ダミー）作業が終わりました。",
                Emotion: CreateEmotion(EmotionComponents.Joy, joy: 0.7, curiosity: 0.2, valence: 0.5, arousal: 0.4),
                Intent: new ActionIntent { Name = IntentNames.Express, Expression = Expressions.Happy });
        }
        else if (text.Contains("手を振", StringComparison.Ordinal))
        {
            decision = new DialogueDecision(
                ReplyText: "（ダミー）手を振りますね。",
                Emotion: CreateEmotion(EmotionComponents.Joy, joy: 0.7, curiosity: 0.3, valence: 0.5, arousal: 0.5),
                Intent: new ActionIntent { Name = IntentNames.Gesture, GestureName = Gestures.Wave });
        }
        else if (text.Contains("うなず", StringComparison.Ordinal))
        {
            decision = new DialogueDecision(
                ReplyText: "（ダミー）うなずきますね。",
                Emotion: CreateEmotion(EmotionComponents.Joy, joy: 0.5, curiosity: 0.3, valence: 0.3, arousal: 0.3),
                Intent: new ActionIntent { Name = IntentNames.Gesture, GestureName = Gestures.Nod });
        }
        else if (text.Contains("座", StringComparison.Ordinal))
        {
            decision = new DialogueDecision(
                ReplyText: "（ダミー）椅子に座りますね。",
                Emotion: CreateEmotion(EmotionComponents.Joy, joy: 0.6, curiosity: 0.2, valence: 0.3, arousal: 0.3),
                Intent: new ActionIntent { Name = IntentNames.Sit });
        }
        else if (text.Contains("仕事", StringComparison.Ordinal) || text.Contains("作業", StringComparison.Ordinal))
        {
            decision = new DialogueDecision(
                ReplyText: "（ダミー）作業を始めますね。",
                Emotion: CreateEmotion(EmotionComponents.Curiosity, joy: 0.3, curiosity: 0.7, valence: 0.3, arousal: 0.6),
                Intent: new ActionIntent { Name = IntentNames.Work });
        }
        else if (text.Contains("立", StringComparison.Ordinal))
        {
            decision = new DialogueDecision(
                ReplyText: "（ダミー）立ち上がって待機しますね。",
                Emotion: CreateEmotion(EmotionComponents.Joy, joy: 0.4, curiosity: 0.2, valence: 0.2, arousal: 0.4),
                Intent: new ActionIntent { Name = IntentNames.Idle });
        }
        else
        {
            // Leave DurationMs null so System Core's Command Translator applies the default 6000 ms (message-contract 6.1).
            decision = new DialogueDecision(
                ReplyText: $"（ダミー）「{text}」ですね、笑顔で応えます。",
                Emotion: CreateEmotion(EmotionComponents.Joy, joy: 0.8, curiosity: 0.3, valence: 0.6, arousal: 0.5),
                Intent: new ActionIntent { Name = IntentNames.Express, Expression = Expressions.Happy });
        }

        return Task.FromResult(decision);
    }

    private static Emotion CreateEmotion(string dominant, double joy = 0.0, double sadness = 0.0,
        double anger = 0.0, double surprise = 0.0, double curiosity = 0.0, double boredom = 0.0,
        double valence = 0.0, double arousal = 0.0) => new()
    {
        Components = new Dictionary<string, double>
        {
            [EmotionComponents.Joy] = joy,
            [EmotionComponents.Sadness] = sadness,
            [EmotionComponents.Anger] = anger,
            [EmotionComponents.Surprise] = surprise,
            [EmotionComponents.Curiosity] = curiosity,
            [EmotionComponents.Boredom] = boredom
        },
        Dominant = dominant,
        Mood = new Mood { Valence = valence, Arousal = arousal }
    };
}
