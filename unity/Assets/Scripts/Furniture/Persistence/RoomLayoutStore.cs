using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Serene.Shared;

internal static class RoomLayoutStore
{
    // Sample furniture that no longer ships (the shark chair, removed 2026-12-23). A layout saved before that
    // still names it; without this the unknown model id would fail the whole layout and block saving.
    private static readonly string[] RetiredModelIds = { "shark-chair", "scene-copy:shark-chair-01" };

    public static RoomLayout Load(string path)
    {
        string json = File.ReadAllText(path);
        var layout = JsonUtility.FromJson<RoomLayout>(json);
        if (layout == null) throw new InvalidDataException("配置データが空です。");
        // Versions 1/2 kept the single furniture placement at the JSON root.
        if (layout.version == 1 || layout.version == 2)
            layout.items = new[] { JsonUtility.FromJson<FurniturePlacement>(json) };
        // Validate every version before the controller changes any scene objects.
        // The original position-only format did not serialize rotation or scale.
        if (layout.version == 1 && layout.items[0] != null)
        {
            layout.items[0].localRotation = Quaternion.identity;
            layout.items[0].localScale = Vector3.one;
        }
        if (layout.version < 1 || layout.version > 10 || layout.items == null ||
            (layout.version >= 5 && layout.removedInitialIds == null))
            throw new InvalidDataException("配置データの形式を読み込めませんでした。");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (FurniturePlacement item in layout.items)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.id) || !ids.Add(item.id))
                throw new InvalidDataException("保存データに空または重複した家具IDがあります。");
            FurniturePlacementValidator.Validate(item);
        }
        var removed = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in layout.removedInitialIds ?? Array.Empty<string>())
            if (string.IsNullOrWhiteSpace(id) || ids.Contains(id) || !removed.Add(id))
                throw new InvalidDataException("保存データの削除一覧と配置一覧が一致しません。");
        if (layout.version >= 3)
            layout.items = Array.FindAll(layout.items, item => Array.IndexOf(RetiredModelIds, item.modelId) < 0);
        return layout;
    }

    public static void Save(string path, RoomLayout layout)
    {
        if (layout == null) throw new ArgumentNullException(nameof(layout));
        AtomicFile.WriteText(path, JsonUtility.ToJson(layout, true), backup: true);
    }
}
