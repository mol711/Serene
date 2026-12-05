#nullable enable
using System.IO;
using Newtonsoft.Json;
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

// Read-only persona definition stored at <memoryPath>/persona.json (message-contract 5.4).
public sealed class PersonaDocument
{
    public int Version { get; set; } = 1;
    public string? PersonaId { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
    public Dictionary<string, double>? Traits { get; set; }

    public static PersonaDocument? TryLoad(string memoryPath, Action<string>? log = null)
    {
        string path = MemoryPathGuard.ResolveInside(memoryPath, "persona.json");
        if (!File.Exists(path)) return null;
        try
        {
            string json = File.ReadAllText(path);
            return JsonConvert.DeserializeObject<PersonaDocument>(json, ContractJson.Settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log?.Invoke($"Failed to read persona.json: {ex.Message}");
            return null;
        }
    }
}

// Ensures Agent Core never accesses or writes files outside the assigned memoryPath (message-contract 5.4).
internal static class MemoryPathGuard
{
    public static string NormalizeRoot(string memoryPath)
    {
        if (string.IsNullOrWhiteSpace(memoryPath))
            throw new ArgumentException("memoryPath is required.", nameof(memoryPath));
        return Path.GetFullPath(memoryPath);
    }

    public static string ResolveInside(string memoryPath, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)
            throw new ArgumentException("Invalid file name.", nameof(fileName));
        string root = NormalizeRoot(memoryPath);
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string target = Path.GetFullPath(Path.Combine(root, fileName));
        if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Resolved path escapes memoryPath.");
        return target;
    }
}
