#nullable enable
using System.IO;
using System.Runtime.InteropServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Serene.Desktop;

// Sets the still image of the room as the Windows wallpaper of the primary monitor while the character is the mascot,
// and puts the user's own wallpaper back. The user's wallpaper is written to a restore file before the first change,
// so a Serene that crashed restores it at its next start.
// Limits: a slideshow comes back as its current picture; a solid color background comes back as no picture.
internal sealed class DesktopWallpaperService
{
    public const string RestoreFileName = "wallpaper-restore.json";

    private readonly string restorePath;
    private readonly SessionLog log;
    private readonly IWallpaperApi api;
    private string? appliedPath;

    public DesktopWallpaperService(string settingsDirectory, SessionLog log, IWallpaperApi? api = null)
    {
        restorePath = Path.Combine(settingsDirectory, RestoreFileName);
        this.log = log;
        this.api = api ?? new ComWallpaperApi();
    }

    public bool HasRestorePoint => File.Exists(restorePath);

    public const long MaxImageBytes = 50L * 1024 * 1024;
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp"
    };

    public static bool IsSafeImagePath(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return false;
        string trimmed = imagePath.Trim();
        foreach (char c in trimmed)
        {
            if (c is '\r' or '\n' or '\0') return false;
        }
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal) ||
            trimmed.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            return false;
        }

        string full;
        try { full = Path.GetFullPath(trimmed); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }

        if (full.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        if (!AllowedExtensions.Contains(Path.GetExtension(full))) return false;
        try
        {
            var info = new FileInfo(full);
            if (!info.Exists || info.Length == 0 || info.Length > MaxImageBytes) return false;
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            DirectoryInfo? dir = info.Directory;
            while (dir is not null)
            {
                if (dir.Parent is not null && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                    return false;
                dir = dir.Parent;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        return true;
    }

    // imagePath: a PNG the renderer wrote. The same path twice does nothing.
    public bool Apply(string imagePath)
    {
        if (!IsSafeImagePath(imagePath))
        {
            log.Append("Wallpaper: refused invalid still image path.");
            return false;
        }
        if (string.Equals(appliedPath, imagePath, StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            if (!File.Exists(imagePath)) throw new FileNotFoundException("still image not found", imagePath);
            string monitor = api.PrimaryMonitorId();
            if (!HasRestorePoint)
            {
                var saved = new JObject
                {
                    ["monitorId"] = monitor,
                    ["wallpaper"] = api.GetWallpaper(monitor),
                    ["position"] = api.GetPosition()
                };
                Serene.Shared.AtomicFile.WriteText(restorePath, saved.ToString(Formatting.Indented));
            }
            api.SetPosition(WallpaperPosition.Fill);
            api.SetWallpaper(monitor, imagePath);
            appliedPath = imagePath;
            log.Append("Wallpaper: the room's still image is set.");
            return true;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            log.Append($"Wallpaper: could not set the still image ({ex.GetType().Name}).");
            return false;
        }
    }

    // Back to the user's own wallpaper. Nothing to do when Serene did not change it.
    public bool Restore()
    {
        appliedPath = null;
        if (!HasRestorePoint) return true;
        try
        {
            JObject saved = JObject.Parse(File.ReadAllText(restorePath));
            string monitor = (string?)saved["monitorId"] ?? api.PrimaryMonitorId();
            int position = saved["position"]?.Type == JTokenType.Integer ? (int)saved["position"]! : WallpaperPosition.Fill;
            api.SetPosition(position);
            api.SetWallpaper(monitor, (string?)saved["wallpaper"] ?? string.Empty);
            File.Delete(restorePath);
            log.Append("Wallpaper: the user's wallpaper is back.");
            return true;
        }
        catch (Exception ex) when (IsExpected(ex) || ex is JsonException)
        {
            log.Append($"Wallpaper: could not restore the user's wallpaper ({ex.GetType().Name}); kept {RestoreFileName}.");
            return false;
        }
    }

    private static bool IsExpected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or COMException or InvalidOperationException or InvalidCastException;
}

internal static class WallpaperPosition
{
    // DESKTOP_WALLPAPER_POSITION: DWPOS_FILL fills the monitor, cropping to keep the picture's shape.
    public const int Fill = 4;
}

// The Windows calls, apart so the tests can check the restore file without changing the real wallpaper.
internal interface IWallpaperApi
{
    string PrimaryMonitorId();
    string GetWallpaper(string monitorId);
    void SetWallpaper(string monitorId, string path);
    int GetPosition();
    void SetPosition(int position);
}

internal sealed class ComWallpaperApi : IWallpaperApi
{
    private static IDesktopWallpaper Create() =>
        (IDesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD"))!)!;

    // The primary monitor is the one at the origin of the virtual screen.
    public string PrimaryMonitorId()
    {
        IDesktopWallpaper wallpaper = Create();
        uint count = wallpaper.GetMonitorDevicePathCount();
        string? first = null;
        for (uint i = 0; i < count; i++)
        {
            string id = wallpaper.GetMonitorDevicePathAt(i);
            first ??= id;
            WallpaperRect rect = wallpaper.GetMonitorRECT(id);
            if (rect.Left == 0 && rect.Top == 0 && rect.Right > 0) return id;
        }
        return first ?? throw new InvalidOperationException("no monitor");
    }

    public string GetWallpaper(string monitorId) => Create().GetWallpaper(monitorId) ?? string.Empty;
    public void SetWallpaper(string monitorId, string path) => Create().SetWallpaper(monitorId, path);
    public int GetPosition() => Create().GetPosition();
    public void SetPosition(int position) => Create().SetPosition(position);

    [StructLayout(LayoutKind.Sequential)]
    private struct WallpaperRect { public int Left, Top, Right, Bottom; }

    // IDesktopWallpaper (shobjidl_core.h), methods in vtable order up to the ones used here.
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint monitorIndex);
        uint GetMonitorDevicePathCount();
        WallpaperRect GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(int position);
        int GetPosition();
    }
}
