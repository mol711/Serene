#nullable disable
using Newtonsoft.Json.Linq;

namespace Serene.Shared.Contract
{
    // ambient.pause (contract version 1.9, message-contract 5.12):
    // System Core pauses ambient behavior for `seconds` (integer 0..3600; 0 clears the pause).
    public static class AmbientPauseRules
    {
        public const int MinSeconds = 0;
        public const int MaxSeconds = 3600;
        public const int DefaultPauseSeconds = 300;

        public static bool IsValid(int? seconds) =>
            seconds.HasValue && seconds.Value >= MinSeconds && seconds.Value <= MaxSeconds;

        // Validates both range and strict JSON integer type when the raw command payload is present.
        public static bool TryValidate(JObject payload, int? seconds, out int validSeconds)
        {
            validSeconds = 0;
            if (!IsValid(seconds)) return false;
            if (payload != null)
            {
                if (!(payload["args"] is JObject argsObj) ||
                    !argsObj.TryGetValue("seconds", out JToken token) ||
                    token.Type != JTokenType.Integer)
                {
                    return false;
                }
            }
            validSeconds = seconds.Value;
            return true;
        }
    }
}
