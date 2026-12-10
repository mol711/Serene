#nullable enable
using System.Diagnostics;
using System.IO;

namespace Serene.Desktop;

// Appends timestamped lines to a log file in the settings directory.
// When the file reaches maxBytes it is rotated: name.log -> name.1.log -> ... -> name.{generations}.log (oldest dropped).
internal sealed class SessionLog
{
    public const string DefaultFileName = "session.log";
    public const string CrashFileName = "crash.log";
    public const long DefaultMaxBytes = 5 * 1024 * 1024;
    public const int DefaultGenerations = 3;

    private readonly string directory;
    private readonly string fileName;
    private readonly long maxBytes;
    private readonly int generations;
    private readonly object gate = new();

    public SessionLog(string directory, string fileName = DefaultFileName,
        long maxBytes = DefaultMaxBytes, int generations = DefaultGenerations)
    {
        if (maxBytes < 1) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        if (generations < 1) throw new ArgumentOutOfRangeException(nameof(generations));
        this.directory = directory;
        this.fileName = fileName;
        this.maxBytes = maxBytes;
        this.generations = generations;
    }

    public string LogPath => Path.Combine(directory, fileName);

    // Path of rotated generation n (1 = newest).
    public string GetRotatedPath(int generation) =>
        Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(fileName)}.{generation}{Path.GetExtension(fileName)}");

    public void Append(string message)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(directory);
                RotateIfNeeded();
                File.AppendAllText(LogPath, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"ログを書き込めませんでした: {ex.Message}");
            }
        }
    }

    private void RotateIfNeeded()
    {
        var current = new FileInfo(LogPath);
        if (!current.Exists || current.Length < maxBytes) return;

        string oldest = GetRotatedPath(generations);
        if (File.Exists(oldest)) File.Delete(oldest);
        for (int generation = generations - 1; generation >= 1; generation--)
        {
            string source = GetRotatedPath(generation);
            if (File.Exists(source)) File.Move(source, GetRotatedPath(generation + 1));
        }
        File.Move(LogPath, GetRotatedPath(1));
    }
}
