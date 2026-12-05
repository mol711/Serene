#nullable enable
using System.Diagnostics;
using System.IO;

namespace Serene.Desktop;

internal sealed class SessionLog
{
    private readonly string directory;
    public SessionLog(string directory) { this.directory = directory; }

    public string LogPath => Path.Combine(directory, "session.log");

    public void Append(string message)
    {
        try
        {
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "session.log"), $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"セッションログを書き込めませんでした: {ex.Message}");
        }
    }
}
