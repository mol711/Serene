#nullable enable
namespace Serene.Desktop.Voice;

// What the ASR returned is sent only if it has something to say: not empty, not only spaces or punctuation.
internal static class VoiceInputText
{
    public static bool IsSendable(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.Any(c => char.IsLetterOrDigit(c));
}
