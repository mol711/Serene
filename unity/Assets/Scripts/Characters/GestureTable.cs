using System;
using System.Collections.Generic;
using Serene.Shared.Contract;
using UnityEngine;

// Maps contract gesture names (e.g. "wave") to Animator state names (e.g. "Gesture_Wave")
// so 3D artists can swap clips or add states without modifying code.
// Loaded from Assets/Resources/Serene/GestureTable.asset (no scene or prefab wiring needed).
[CreateAssetMenu(menuName = "Serene/Gesture Table", fileName = "GestureTable")]
public sealed class GestureTable : ScriptableObject
{
    public const string ResourcePath = "Serene/GestureTable";
    public const string StatePrefix = "Gesture_";

    [Serializable]
    public sealed class Entry
    {
        [Tooltip("契約のジェスチャー名（例: wave, nod）。")]
        public string gestureName = "";

        [Tooltip("Animator の Base Layer にあるステート名（例: Gesture_Wave）。")]
        public string stateName = "";
    }

    [SerializeField] private List<Entry> entries = new List<Entry>();

    public IReadOnlyList<Entry> Entries => entries;

    public static GestureTable LoadDefault() => Resources.Load<GestureTable>(ResourcePath);

    public bool TryGetStateName(string gestureName, out string stateName)
    {
        stateName = null;
        if (string.IsNullOrWhiteSpace(gestureName) || entries == null) return false;

        string key = gestureName.Trim();
        foreach (Entry entry in entries)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.gestureName) || string.IsNullOrWhiteSpace(entry.stateName))
                continue;
            if (string.Equals(entry.gestureName.Trim(), key, StringComparison.Ordinal))
            {
                stateName = entry.stateName.Trim();
                return true;
            }
        }
        return false;
    }

    public List<string> CollectPrefixedStateNames()
    {
        var result = new List<string>();
        if (entries == null) return result;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Entry entry in entries)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.stateName)) continue;
            string name = entry.stateName.Trim();
            if (name.StartsWith(StatePrefix, StringComparison.Ordinal) && seen.Add(name))
                result.Add(name);
        }
        return result;
    }

    public void SetDefaultEntries()
    {
        entries = new List<Entry>
        {
            new Entry { gestureName = Gestures.Wave, stateName = "Gesture_Wave" },
            new Entry { gestureName = Gestures.Nod, stateName = "Gesture_Nod" },
            new Entry { gestureName = Gestures.Stretch, stateName = "Gesture_Stretch" },
            new Entry { gestureName = Gestures.Sleepy, stateName = "Gesture_Sleepy" },
            new Entry { gestureName = Gestures.Think, stateName = "Gesture_Think" },
            new Entry { gestureName = Gestures.Surprise, stateName = "Gesture_Surprise" }
        };
    }
}
