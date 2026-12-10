#nullable disable
using System;
using System.Collections.Generic;

namespace Serene.Characters
{
    public enum ModelSetDecision
    {
        Switch,
        AlreadyCurrent,
        NotPossible
    }

    // Pure, Unity-independent switch decision for character.command verb "model.set" (message-contract §5.8, U3).
    // Compiled by both Unity and RegressionTests.
    public static class CharacterModelSwitchPolicy
    {
        public static ModelSetDecision EvaluateModelSet(
            string requestedModelId,
            string currentModelId,
            IReadOnlyList<string> loadedModelIds,
            bool isSwitchInProgress,
            bool isStandingIdle)
        {
            if (isSwitchInProgress || string.IsNullOrWhiteSpace(requestedModelId))
                return ModelSetDecision.NotPossible;

            string target = requestedModelId.Trim();
            bool isLoaded = false;
            if (loadedModelIds != null)
            {
                for (int i = 0; i < loadedModelIds.Count; i++)
                {
                    string candidate = loadedModelIds[i];
                    if (!string.IsNullOrWhiteSpace(candidate) &&
                        string.Equals(candidate.Trim(), target, StringComparison.Ordinal))
                    {
                        isLoaded = true;
                        break;
                    }
                }
            }

            if (!isLoaded)
                return ModelSetDecision.NotPossible;

            string current = string.IsNullOrWhiteSpace(currentModelId) ? null : currentModelId.Trim();
            if (string.Equals(current, target, StringComparison.Ordinal))
                return ModelSetDecision.AlreadyCurrent;

            if (!isStandingIdle)
                return ModelSetDecision.NotPossible;

            return ModelSetDecision.Switch;
        }
    }
}
