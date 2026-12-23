#nullable enable
using System.IO;
using System.Text;
using Serene.Characters;
using Serene.Shared.Contract;

namespace Serene.Desktop;

internal sealed class AddedCharacterEntry
{
    public string ModelId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string File { get; set; } = string.Empty;
}

internal sealed class CharacterRosterSettings
{
    public List<AddedCharacterEntry> Added { get; set; } = new();
    public List<string> Order { get; set; } = new();
    public string? StartupModelId { get; set; }
}

// Generates valid CharacterModelId slugs (lowercase ASCII letters, digits, hyphens) from displayName or filename,
// falling back to "model" for non-ASCII names and appending -2, -3, ... on collision (U3 §1).
internal static class CharacterModelIdGenerator
{
    public const string FallbackBaseId = "model";
    public const int MaxBaseLength = 48;

    public static string Generate(
        string? displayName,
        string? sourceFilePath,
        IEnumerable<string>? existingModelIds)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        if (existingModelIds is not null)
        {
            foreach (string id in existingModelIds)
            {
                if (!string.IsNullOrWhiteSpace(id))
                    used.Add(id.Trim());
            }
        }

        string baseSlug = Slugify(displayName);
        if (string.IsNullOrEmpty(baseSlug) && !string.IsNullOrWhiteSpace(sourceFilePath))
        {
            string fileName = Path.GetFileNameWithoutExtension(sourceFilePath);
            baseSlug = Slugify(fileName);
        }
        if (string.IsNullOrEmpty(baseSlug) || !CharacterModelId.IsValid(baseSlug))
            baseSlug = FallbackBaseId;

        if (!used.Contains(baseSlug))
            return baseSlug;

        for (int suffix = 2; suffix < int.MaxValue; suffix++)
        {
            string candidate = $"{baseSlug}-{suffix}";
            if (!used.Contains(candidate) && CharacterModelId.IsValid(candidate))
                return candidate;
        }

        throw new InvalidOperationException("Could not generate a unique modelId.");
    }

    public static string Slugify(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        string normalized = input.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var sb = new StringBuilder(Math.Min(normalized.Length, MaxBaseLength));
        bool lastWasHyphen = true;

        foreach (char c in normalized)
        {
            bool isAlphaNum = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
            if (isAlphaNum)
            {
                if (sb.Length >= MaxBaseLength) break;
                sb.Append(c);
                lastWasHyphen = false;
            }
            else if (!lastWasHyphen && sb.Length > 0 && sb.Length < MaxBaseLength)
            {
                sb.Append('-');
                lastWasHyphen = true;
            }
        }

        while (sb.Length > 0 && sb[^1] == '-')
            sb.Length--;

        return sb.ToString();
    }
}

// Validates candidate VRM files on System Core before copying: size <= 200 MB and leading 4 bytes == "glTF" (U3 §1).
internal static class VrmFilePreValidator
{
    public const long MaxVrmBytes = 200L * 1024 * 1024;
    private const uint GlbMagic = 0x46546C67;

    public static (bool IsValid, string? FailureReason) Validate(string? sourcePath, long maxBytes = MaxVrmBytes)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return (false, RosterFailureReasons.FileNotFound);

        try
        {
            using FileStream stream = File.Open(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = stream.Length;
            if (length > maxBytes)
                return (false, RosterFailureReasons.TooLarge);
            if (length < 4)
                return (false, RosterFailureReasons.InvalidVrm);

            byte[] header = new byte[4];
            int read = stream.Read(header, 0, 4);
            if (read < 4)
                return (false, RosterFailureReasons.InvalidVrm);

            uint magic = (uint)(header[0] | (header[1] << 8) | (header[2] << 16) | (header[3] << 24));
            if (magic != GlbMagic)
                return (false, RosterFailureReasons.InvalidVrm);

            return (true, null);
        }
        catch (FileNotFoundException)
        {
            return (false, RosterFailureReasons.FileNotFound);
        }
        catch (DirectoryNotFoundException)
        {
            return (false, RosterFailureReasons.FileNotFound);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, RosterFailureReasons.InvalidVrm);
        }
    }
}
