#nullable enable
using System;
using System.IO;
using System.Text.Json;

namespace Serene.Desktop;

internal sealed class SettingsStore
{
    private readonly string settingsPath;
    public SettingsStore(string directory) { settingsPath = Path.Combine(directory, "settings.json"); }

    public string? LoadImagePath()
    {
        try
        {
            string json = File.ReadAllText(settingsPath);
            return JsonSerializer.Deserialize<Settings>(json)?.ImagePath;
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void SaveImagePath(string imagePath)
    {
        string json = JsonSerializer.Serialize(new Settings(imagePath));
        Serene.Shared.AtomicFile.WriteText(settingsPath, json, backup: true);
    }

    private sealed record Settings(string ImagePath);
}