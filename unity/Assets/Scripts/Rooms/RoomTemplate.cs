using System;
using System.Collections.Generic;
using UnityEngine;

internal sealed class RoomTemplate
{
    private const string PreferenceKey = "Serene.Phase1.RoomTemplate";
    private static readonly RoomTemplate Cozy = new RoomTemplate("cozy", "Cozy Room", "");
    private static readonly RoomTemplate Overview = new RoomTemplate("overview", "Overview Room", "-overview");
    private static readonly RoomTemplate Relax = new RoomTemplate("relax", "Relax Room", "-relax");
    public static IReadOnlyList<RoomTemplate> Available { get; } = Array.AsReadOnly(new[] { Cozy, Overview, Relax });

    public string Name { get; }
    public string Id { get; }
    private string FileSuffix { get; }

    private RoomTemplate(string id, string name, string fileSuffix)
    {
        Id = id;
        Name = name;
        FileSuffix = fileSuffix;
    }

    public static RoomTemplate LoadSelection()
    {
        string id = PlayerPrefs.GetString(PreferenceKey);
        foreach (RoomTemplate room in Available)
        {
            if (room.Id == id) return room;
        }
        return Cozy;
    }

    public void SaveSelection()
    {
        PlayerPrefs.SetString(PreferenceKey, Id);
        PlayerPrefs.Save();
    }

    // "room3": the classic room in the designer's sketch layout (2026-12-13). Layouts and camera views saved
    // for earlier rooms ("phase1-*.json", the first classic layout "room2-*.json") would put furniture and the
    // camera in the wrong places, so each layout keeps its own files. The old files are left where they are.
    public string SettingsFile(string kind) => $"room3-{kind}{FileSuffix}.json";

    public void ApplyDefaults(Camera camera)
    {
        if (this == Cozy || camera == null) return;

        Color lightTint;
        float lightIntensity;
        if (this == Overview)
        {
            if (camera.orthographic) camera.orthographicSize *= 1.25f;
            else camera.fieldOfView = Mathf.Min(camera.fieldOfView + 15f, 100f);
            lightTint = new Color(0.91f, 0.96f, 1f);
            lightIntensity = 1f;
        }
        else
        {
            Transform view = camera.transform;
            Vector3 focus = view.position + view.forward * 4f;
            Vector3 position = view.position + Vector3.up * 0.55f;
            view.SetPositionAndRotation(position, Quaternion.LookRotation(focus - position));
            lightTint = new Color(1f, 0.85f, 0.72f);
            lightIntensity = 0.72f;
        }

        foreach (Light light in UnityEngine.Object.FindObjectsByType<Light>())
        {
            if (light.gameObject.scene != camera.gameObject.scene || light.type != LightType.Directional) continue;
            light.color *= lightTint;
            light.intensity *= lightIntensity;
        }
    }
}
