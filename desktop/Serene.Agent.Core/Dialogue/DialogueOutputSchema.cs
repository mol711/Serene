#nullable enable
using Newtonsoft.Json.Linq;
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

// Single source of truth for the structured output JSON schema shared by
// System Core's Gemini Model Provider (response_format) and Agent Core's LlmDialogueResponder.
public static class DialogueOutputSchema
{
    public const string NoIntentName = "none";

    public static JObject CreateResponseFormat() => new()
    {
        ["type"] = "text",
        ["mime_type"] = "application/json",
        ["schema"] = CreateSchema()
    };

    public static JObject CreateSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JObject
        {
            ["reply"] = new JObject
            {
                ["type"] = "string",
                ["description"] = "Natural conversational reply in character, or only the exact requested line when the user specifies what to say."
            },
            ["emotion"] = new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["components"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            [EmotionComponents.Joy] = new JObject { ["type"] = "number" },
                            [EmotionComponents.Sadness] = new JObject { ["type"] = "number" },
                            [EmotionComponents.Anger] = new JObject { ["type"] = "number" },
                            [EmotionComponents.Surprise] = new JObject { ["type"] = "number" },
                            [EmotionComponents.Curiosity] = new JObject { ["type"] = "number" },
                            [EmotionComponents.Boredom] = new JObject { ["type"] = "number" }
                        },
                        ["required"] = new JArray(
                            EmotionComponents.Joy,
                            EmotionComponents.Sadness,
                            EmotionComponents.Anger,
                            EmotionComponents.Surprise,
                            EmotionComponents.Curiosity,
                            EmotionComponents.Boredom)
                    },
                    ["dominant"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray(
                            EmotionComponents.Joy,
                            EmotionComponents.Sadness,
                            EmotionComponents.Anger,
                            EmotionComponents.Surprise,
                            EmotionComponents.Curiosity,
                            EmotionComponents.Boredom)
                    },
                    ["mood"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["valence"] = new JObject { ["type"] = "number" },
                            ["arousal"] = new JObject { ["type"] = "number" }
                        },
                        ["required"] = new JArray("valence", "arousal")
                    }
                },
                ["required"] = new JArray("components", "dominant", "mood")
            },
            ["intent"] = new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["name"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray(
                            NoIntentName,
                            IntentNames.Express,
                            IntentNames.Idle,
                            IntentNames.Sit,
                            IntentNames.Work,
                            IntentNames.Gesture,
                            IntentNames.MoveDisplay,
                            IntentNames.DelegateTask)
                    },
                    ["furnitureId"] = new JObject
                    {
                        ["type"] = "string"
                    },
                    ["gestureName"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray(
                            Gestures.Wave,
                            Gestures.Nod,
                            Gestures.Stretch,
                            Gestures.Sleepy,
                            Gestures.Think,
                            Gestures.Surprise)
                    },
                    ["summary"] = new JObject
                    {
                        ["type"] = "string"
                    },
                    ["kind"] = new JObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JArray(
                            TaskKinds.Task,
                            TaskKinds.Search)
                    },
                    ["query"] = new JObject
                    {
                        ["type"] = "string"
                    }
                },
                ["required"] = new JArray("name")
            },
            ["toolCall"] = new JObject
            {
                ["type"] = "object",
                ["description"] = "Optional MCP tool invocation when an available tool is needed before answering.",
                ["properties"] = new JObject
                {
                    ["name"] = new JObject { ["type"] = "string" },
                    ["argumentsJson"] = new JObject { ["type"] = "string" }
                },
                ["required"] = new JArray("name", "argumentsJson")
            },
            ["kbUpdates"] = new JObject
            {
                ["type"] = "array",
                ["description"] = "Optional knowledge base updates explicitly requested by the user in this turn.",
                ["items"] = new JObject
                {
                    ["type"] = "object",
                    ["properties"] = new JObject
                    {
                        ["op"] = new JObject
                        {
                            ["type"] = "string",
                            ["enum"] = new JArray(
                                KbUpdateOps.SetRelationship,
                                KbUpdateOps.RememberUserFact,
                                KbUpdateOps.Forget)
                        },
                        ["key"] = new JObject
                        {
                            ["type"] = "string",
                            ["enum"] = new JArray(
                                KbRelationshipKeys.SpeechStyle,
                                KbRelationshipKeys.UserCallName)
                        },
                        ["value"] = new JObject { ["type"] = "string" },
                        ["text"] = new JObject { ["type"] = "string" },
                        ["note_id"] = new JObject { ["type"] = "string" }
                    },
                    ["required"] = new JArray("op")
                }
            }
        },
        ["required"] = new JArray("reply", "emotion", "intent")
    };
}
