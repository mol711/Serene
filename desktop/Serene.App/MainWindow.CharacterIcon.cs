#nullable enable
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Serene.Desktop;

// The app icon follows the selected AI persona (or an added VRM's own icon): the tray icon and every window's
// title bar / taskbar icon. CharacterIconResolver has the order.
public partial class MainWindow
{
    private bool characterIconApplied;
    private string? characterIconPath;
    private ImageSource? characterIconImage;
    private string? cachedStartupModelId;
    private bool startupModelIdLoaded;

    // Every window (settings, dialogs) gets the current icon when it opens.
    private static bool windowIconHandlerRegistered;

    private void InitializeCharacterIcon()
    {
        if (!windowIconHandlerRegistered)
        {
            windowIconHandlerRegistered = true;
            EventManager.RegisterClassHandler(typeof(Window), LoadedEvent, new RoutedEventHandler((sender, _) =>
            {
                if (sender is Window window && Application.Current?.MainWindow is MainWindow main)
                    window.Icon = main.characterIconImage;
            }));
        }
        RefreshCharacterIcon();
    }

    // The startup model may have changed (models section); read it again on the next refresh.
    private void InvalidateStartupModelForIcon() => startupModelIdLoaded = false;

    // force: reload even when the path is the same (an added VRM's icon was replaced).
    private void RefreshCharacterIcon(bool force = false)
    {
        bool connected = runtimeLink.IsConnected;
        string? active = connected ? runtimeLink.State?.Character?.ModelId : null;
        string? startup = null;
        if (!connected || string.IsNullOrWhiteSpace(active))
        {
            if (!startupModelIdLoaded)
            {
                cachedStartupModelId = settings.LoadCharacterSettings(message => sessionLog.Append("Settings " + message)).StartupModelId;
                startupModelIdLoaded = true;
            }
            startup = cachedStartupModelId;
        }

        string? modelId = CharacterIconResolver.ChooseModelId(connected, active, startup);
        string? path = CharacterIconResolver.ResolveIconPath(
            modelId,
            activePersonaId,
            characterRosterManager.CharactersDirectory,
            personaStore.PersonasDirectory,
            Path.Combine(AppContext.BaseDirectory, "Assets", "Personas"));
        if (!force && characterIconApplied && string.Equals(path, characterIconPath, StringComparison.OrdinalIgnoreCase)) return;

        characterIconApplied = true;
        characterIconPath = path;
        characterIconImage = LoadWindowIcon(path);
        foreach (Window window in Application.Current.Windows) window.Icon = characterIconImage;
        trayIcon?.SetIcon(path);
    }

    private ImageSource? LoadWindowIcon(string? path)
    {
        if (path is null) return null;
        try
        {
            BitmapFrame frame = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException or ArgumentException or UnauthorizedAccessException or FormatException)
        {
            sessionLog.Append($"Could not load the character icon ({ex.GetType().Name}).");
            return null;
        }
    }
}
