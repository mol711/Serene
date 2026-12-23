#nullable enable
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Serene.Desktop.Voice;

// Text handling for read-aloud (V2): drop what should not be spoken and split into sentences,
// so the first sentence can play while the next one is synthesized.
internal static partial class SpeechText
{
    public const int MaxSentenceChars = 120;
    private static readonly char[] SentenceEnds = { '。', '！', '？', '!', '?', '\n' };

    [GeneratedRegex(@"```.*?(```|$)", RegexOptions.Singleline)]
    private static partial Regex CodeFence();
    [GeneratedRegex(@"https?://\S+")]
    private static partial Regex Url();
    [GeneratedRegex(@"[ \t　]+")]
    private static partial Regex Spaces();

    public static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string s = CodeFence().Replace(text, " ");
        s = Url().Replace(s, " ");
        s = s.Replace("`", "").Replace("*", "").Replace("#", "");
        var builder = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(s, i);
            if (char.IsSurrogatePair(s, i))
            {
                // Astral characters here are emoji and symbols; skip them.
                i++;
                continue;
            }
            if (category is UnicodeCategory.OtherSymbol or UnicodeCategory.Control && s[i] != '\n') continue;
            if (s[i] is '️' or '‍') continue;
            builder.Append(s[i]);
        }
        return Spaces().Replace(builder.ToString(), " ").Trim();
    }

    public static IReadOnlyList<string> SplitSentences(string? text)
    {
        string cleaned = Clean(text);
        var result = new List<string>();
        int start = 0;
        for (int i = 0; i < cleaned.Length; i++)
        {
            if (Array.IndexOf(SentenceEnds, cleaned[i]) < 0) continue;
            int end = i + 1;
            while (end < cleaned.Length && cleaned[end] is '」' or '』' or '）' or ')' or '！' or '？' or '!' or '?') end++;
            Add(result, cleaned[start..end]);
            start = end;
            i = end - 1;
        }
        if (start < cleaned.Length) Add(result, cleaned[start..]);
        return result;
    }

    private static void Add(List<string> result, string piece)
    {
        piece = piece.Trim();
        if (piece.Length == 0 || piece.All(c => char.IsPunctuation(c) || char.IsWhiteSpace(c))) return;
        while (piece.Length > MaxSentenceChars)
        {
            int cut = piece.LastIndexOfAny(new[] { '、', '，', ',' }, MaxSentenceChars - 1);
            cut = cut > 0 ? cut + 1 : MaxSentenceChars;
            result.Add(piece[..cut].Trim());
            piece = piece[cut..].Trim();
        }
        if (piece.Length > 0) result.Add(piece);
    }
}
