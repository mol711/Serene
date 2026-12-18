#nullable enable
using System.Text.RegularExpressions;
using Serene.Shared.Contract;

namespace Serene.Agent.Core;

public sealed record TaskReportMessage(
    string Text,
    Emotion Emotion,
    string Expression);

// Builds dialogue.reply text, emotion and facial expression directly from task.finished
// without calling model.generate (T1 sendback 2).
public static class TaskReportFormatter
{
    public const string CompletedEmptyText = "作業は終わったけど、報告できる内容がなかったよ。";
    public const string FailedGenericText = "作業がうまくいかなかったよ。";
    public const string FailedNotLoggedInText = "Antigravity にログインできていないみたいで、作業を始められなかったよ。";
    public const string FailedCliNotFoundText = "Antigravity CLI が見つからなくて、作業を始められなかったよ。";
    public const string FailedGateUnavailableText = "作業フォルダの確認ができなくて、作業を始められなかったよ。";
    public const string FailedInvalidSearchResultText = "検索結果をうまく読み取れなかったよ。もう一度試してみてね。";
    public const string TimeoutText = "時間内に作業が終わらなかったよ。";
    public const string CancelledText = "作業を中断したよ。";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    // Matches [label](url) and ![label](url), allowing one level of balanced parentheses in the URL.
    private static readonly Regex MarkdownLinkRegex = new(
        @"!?\[([^\]\[\n]*)\]\((?:[^()\n]|\([^()\n]*\))*\)",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex BoldAsteriskRegex = new(
        @"\*\*([^\n]+?)\*\*",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex BoldUnderscoreRegex = new(
        @"(?<![A-Za-z0-9_])__([^\n]+?)__(?![A-Za-z0-9_])",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex HeadingMarkerRegex = new(
        @"^[ \t]*#{1,6}(?:[ \t]+|$)",
        RegexOptions.Compiled | RegexOptions.Multiline,
        RegexTimeout);

    private static readonly Regex ExcessiveBlankLinesRegex = new(
        @"\n{3,}",
        RegexOptions.Compiled,
        RegexTimeout);

    public static TaskReportMessage Build(TaskFinishedPayload? payload)
    {
        string status = (payload?.Status ?? string.Empty).Trim().ToLowerInvariant();
        string reason = (payload?.Reason ?? string.Empty).Trim().ToLowerInvariant();

        switch (status)
        {
            case TaskFinishedStatus.Completed:
            {
                string text;
                if (payload?.Search is TaskSearchResult search)
                {
                    text = FormatSearchCompletedReport(search);
                }
                else
                {
                    string cleaned = StripMarkdown(payload?.Text);
                    text = string.IsNullOrWhiteSpace(cleaned) ? CompletedEmptyText : cleaned;
                }
                return new TaskReportMessage(
                    Text: text,
                    Emotion: CreateEmotion(EmotionComponents.Joy, joy: 0.7, valence: 0.5, arousal: 0.4),
                    Expression: Expressions.Happy);
            }

            case TaskFinishedStatus.Timeout:
                return new TaskReportMessage(
                    Text: TimeoutText,
                    Emotion: CreateEmotion(EmotionComponents.Sadness, sadness: 0.7, valence: -0.5, arousal: 0.3),
                    Expression: Expressions.Sad);

            case TaskFinishedStatus.Cancelled:
                return new TaskReportMessage(
                    Text: CancelledText,
                    Emotion: CreateEmotion(dominant: null, valence: 0.0, arousal: 0.0),
                    Expression: Expressions.Neutral);

            default:
            {
                string text = reason switch
                {
                    TaskFailureReasons.NotLoggedIn => FailedNotLoggedInText,
                    TaskFailureReasons.CliNotFound => FailedCliNotFoundText,
                    TaskFailureReasons.GateUnavailable => FailedGateUnavailableText,
                    TaskFailureReasons.InvalidSearchResult => FailedInvalidSearchResultText,
                    _ => FailedGenericText
                };
                return new TaskReportMessage(
                    Text: text,
                    Emotion: CreateEmotion(EmotionComponents.Sadness, sadness: 0.7, valence: -0.5, arousal: 0.3),
                    Expression: Expressions.Sad);
            }
        }
    }

    private static string FormatSearchCompletedReport(TaskSearchResult search)
    {
        string summary = StripMarkdown(search.Summary);
        if (string.IsNullOrWhiteSpace(summary))
            return CompletedEmptyText;

        List<string> labels = search.Sources?
            .Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Label))
            .Select(s => s.Label.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList() ?? new List<string>();

        if (labels.Count == 0)
            return summary;

        return $"{summary}\n（出典: {string.Join("、", labels)}）";
    }

    // Strips Markdown links ([label](url) -> label, hiding URLs including file:///),
    // bold markers (**text** / __text__ -> text), and leading ATX heading '#' markers.
    public static string StripMarkdown(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string text = raw.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);

        try
        {
            text = MarkdownLinkRegex.Replace(text, "$1");
            text = BoldAsteriskRegex.Replace(text, "$1");
            text = BoldUnderscoreRegex.Replace(text, "$1");
            text = HeadingMarkerRegex.Replace(text, string.Empty);
            text = ExcessiveBlankLinesRegex.Replace(text, "\n\n");
        }
        catch (RegexMatchTimeoutException)
        {
            // Keep partially stripped text safely on pathological input.
        }

        return text.Trim();
    }

    private static Emotion CreateEmotion(
        string? dominant,
        double joy = 0.0,
        double sadness = 0.0,
        double valence = 0.0,
        double arousal = 0.0) => new()
    {
        Components = new Dictionary<string, double>
        {
            [EmotionComponents.Joy] = joy,
            [EmotionComponents.Sadness] = sadness,
            [EmotionComponents.Anger] = 0.0,
            [EmotionComponents.Surprise] = 0.0,
            [EmotionComponents.Curiosity] = 0.0,
            [EmotionComponents.Boredom] = 0.0
        },
        Dominant = dominant,
        Mood = new Mood { Valence = valence, Arousal = arousal }
    };
}
