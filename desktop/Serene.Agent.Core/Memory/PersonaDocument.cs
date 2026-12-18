#nullable enable
using System.IO;
using Newtonsoft.Json;
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

// Read-only persona definition stored at <memoryPath>/persona.json (message-contract 5.4).
public sealed class PersonaDocument
{
    public const int MaxSearchTopicLength = 30;
    public const int MaxSearchTopics = 20;

    public int Version { get; set; } = 1;
    public string? PersonaId { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
    public Dictionary<string, double>? Traits { get; set; }
    public List<string>? SearchTopics { get; set; }

    // Returns validated, deduplicated searchTopics from persona.json only (each <= 30 chars, up to 20 entries).
    public static IReadOnlyList<string> GetValidSearchTopics(PersonaDocument? persona)
    {
        if (persona?.SearchTopics is not { Count: > 0 })
            return Array.Empty<string>();

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? raw in persona.SearchTopics)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed.Length > MaxSearchTopicLength) continue;

            bool hasControl = false;
            foreach (char c in trimmed)
            {
                if (char.IsControl(c))
                {
                    hasControl = true;
                    break;
                }
            }
            if (hasControl) continue;

            if (seen.Add(trimmed))
            {
                result.Add(trimmed);
                if (result.Count >= MaxSearchTopics)
                    break;
            }
        }
        return result;
    }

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
public static class MemoryPathGuard
{
    private static readonly char[] InvalidSegmentChars = Path.GetInvalidFileNameChars();

    public static string NormalizeRoot(string memoryPath)
    {
        if (string.IsNullOrWhiteSpace(memoryPath))
            throw new ArgumentException("memoryPath is required.", nameof(memoryPath));
        return Path.GetFullPath(memoryPath);
    }

    public static string ResolveInside(string memoryPath, string fileName) =>
        ResolveInside(memoryPath, new[] { fileName });

    public static string ResolveInside(string memoryPath, params string[] relativeSegments)
    {
        if (relativeSegments is null || relativeSegments.Length == 0)
            throw new ArgumentException("At least one path segment is required.", nameof(relativeSegments));

        string root = NormalizeRoot(memoryPath);
        string[] parts = new string[relativeSegments.Length + 1];
        parts[0] = root;
        for (int i = 0; i < relativeSegments.Length; i++)
        {
            string segment = relativeSegments[i];
            if (!IsValidSingleSegment(segment))
                throw new ArgumentException($"Invalid path segment '{segment}'.", nameof(relativeSegments));
            parts[i + 1] = segment;
        }

        string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string target = Path.GetFullPath(Path.Combine(parts));
        if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || target.Length <= prefix.Length)
            throw new InvalidOperationException("Resolved path escapes memoryPath.");
        EnsureNoReparsePointInside(target, root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return target;
    }

    private static void EnsureNoReparsePointInside(string target, string normalizedRoot)
    {
        StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string? current = target;
        while (!string.IsNullOrEmpty(current) && current.Length > normalizedRoot.Length)
        {
            try
            {
                FileAttributes attrs = File.GetAttributes(current);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException($"Refusing reparse point inside memoryPath: '{current}'.");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Segment does not exist yet.
            }
            current = Path.GetDirectoryName(current);
            if (string.Equals(current, normalizedRoot, cmp))
                break;
        }
    }

    public static bool TryResolveInsideRelativePath(string memoryPath, string? relativePath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(memoryPath) || string.IsNullOrWhiteSpace(relativePath))
            return false;

        if (Path.IsPathRooted(relativePath) || relativePath.Contains(':', StringComparison.Ordinal))
            return false;

        string[] segments = relativePath.Split(new[] { '/', '\\' }, StringSplitOptions.None);
        if (segments.Length == 0)
            return false;

        try
        {
            fullPath = ResolveInside(memoryPath, segments);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or PathTooLongException or NotSupportedException)
        {
            fullPath = string.Empty;
            return false;
        }
    }

    private static bool IsValidSingleSegment(string? segment)
    {
        if (string.IsNullOrWhiteSpace(segment)) return false;
        if (segment is "." or "..") return false;
        if (segment.IndexOfAny(new[] { '/', '\\', ':', '\0' }) >= 0) return false;
        if (segment.IndexOfAny(InvalidSegmentChars) >= 0) return false;
        if (segment.TrimEnd(' ', '.').Length != segment.Length) return false;
        return true;
    }
}
