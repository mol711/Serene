#nullable disable
using System;
using System.Collections.Generic;

namespace Serene.Characters
{
    // Pure, Unity-independent startup model selection and roster ordering (U3).
    // Compiled by both Unity and RegressionTests.
    // Precedence: startupModelId -> savedModelId (S2) -> fallback ("mogana") -> first available.
    // When startupModelId is explicitly set but unavailable (e.g. failed to load), falls back directly to mogana.
    public static class CharacterStartupModelSelector
    {
        public const string DefaultFallbackModelId = "mogana";

        public static string Resolve(
            IReadOnlyList<string> availableModelIds,
            string startupModelId,
            string savedModelId,
            string fallbackModelId = DefaultFallbackModelId)
        {
            if (availableModelIds == null || availableModelIds.Count == 0)
                return null;

            string normalizedStartup = Normalize(startupModelId);
            if (normalizedStartup != null)
            {
                if (Contains(availableModelIds, normalizedStartup))
                    return normalizedStartup;
                return ResolveFallback(availableModelIds, fallbackModelId);
            }

            string normalizedSaved = Normalize(savedModelId);
            if (normalizedSaved != null && Contains(availableModelIds, normalizedSaved))
                return normalizedSaved;

            return ResolveFallback(availableModelIds, fallbackModelId);
        }

        // Orders available bundled + loaded added modelIds according to requestedOrder,
        // preserving bundled precedence and appending any unlisted IDs at the end.
        public static List<string> BuildOrderedIds(
            IReadOnlyList<string> bundledIds,
            IReadOnlyList<string> addedIds,
            IReadOnlyList<string> requestedOrder)
        {
            var available = new HashSet<string>(StringComparer.Ordinal);
            var bundledClean = new List<string>();
            var addedClean = new List<string>();

            if (bundledIds != null)
            {
                for (int i = 0; i < bundledIds.Count; i++)
                {
                    string id = Normalize(bundledIds[i]);
                    if (id != null && available.Add(id))
                        bundledClean.Add(id);
                }
            }

            if (addedIds != null)
            {
                for (int i = 0; i < addedIds.Count; i++)
                {
                    string id = Normalize(addedIds[i]);
                    if (id != null && available.Add(id))
                        addedClean.Add(id);
                }
            }

            var result = new List<string>(available.Count);
            var emitted = new HashSet<string>(StringComparer.Ordinal);

            if (requestedOrder != null)
            {
                for (int i = 0; i < requestedOrder.Count; i++)
                {
                    string id = Normalize(requestedOrder[i]);
                    if (id != null && available.Contains(id) && emitted.Add(id))
                        result.Add(id);
                }
            }

            for (int i = 0; i < bundledClean.Count; i++)
            {
                string id = bundledClean[i];
                if (emitted.Add(id))
                    result.Add(id);
            }

            for (int i = 0; i < addedClean.Count; i++)
            {
                string id = addedClean[i];
                if (emitted.Add(id))
                    result.Add(id);
            }

            return result;
        }

        private static string ResolveFallback(IReadOnlyList<string> availableModelIds, string fallbackModelId)
        {
            string normalizedFallback = Normalize(fallbackModelId);
            if (normalizedFallback != null && Contains(availableModelIds, normalizedFallback))
                return normalizedFallback;

            for (int i = 0; i < availableModelIds.Count; i++)
            {
                string candidate = Normalize(availableModelIds[i]);
                if (candidate != null)
                    return candidate;
            }

            return null;
        }

        private static bool Contains(IReadOnlyList<string> list, string target)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(Normalize(list[i]), target, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static string Normalize(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            return value.Trim();
        }
    }
}
