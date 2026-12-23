#nullable enable
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Serene.Desktop;

// Applies the active persona's look (Services/PersonaLook.cs). The keys below are used with DynamicResource, so
// replacing them in the application's own resources repaints every open window; removing them restores the default
// from Themes/Icons.xaml.
public partial class MainWindow
{
    private static readonly string[] PersonaLookKeys =
    {
        "SereneGoldBrush", "SereneGoldLineBrush", "SereneMainBackgroundBrush", "SereneSidebarBackgroundBrush",
        "SereneBandBackgroundBrush", "SereneOuterBackgroundBrush", "IconPowerStroke", "IconGearFill", "IconGearStroke",
        "IconChatStroke", "SerenePersonaFace", "SerenePersonaFaceVisibility"
    };

    private PersonaLookStore PersonaLookFiles =>
        new(personaStore.PersonasDirectory, Path.Combine(AppContext.BaseDirectory, "Assets", "Personas"));

    PersonaLookEditState ISettingsHost.GetPersonaLook(string personaId) =>
        PersonaLookFiles.Load(personaId, message => sessionLog.Append(message));

    PersonaLookSaveResult ISettingsHost.SavePersonaLook(string personaId, PersonaLookSaveRequest request)
    {
        PersonaLookSaveResult result = PersonaLookFiles.Save(personaId, request, message => sessionLog.Append(message));
        if (!result.Succeeded) return result;
        sessionLog.Append($"PersonaLook saved for '{personaId}'.");
        if (string.Equals(personaId, activePersonaId, StringComparison.Ordinal))
        {
            ApplyPersonaLook(personaId);
            // icon.ico may have changed under the same path.
            if (characterIconApplied) RefreshCharacterIcon(force: true);
        }
        return result;
    }

    PersonaProfileEditState ISettingsHost.GetPersonaProfile(string personaId) =>
        new PersonaProfileStore(personaStore.PersonasDirectory, Path.Combine(AppContext.BaseDirectory, "Assets", "Personas"))
            .Load(personaId, message => sessionLog.Append(message));

    PersonaLookSaveResult ISettingsHost.SavePersonaProfile(string personaId, PersonaProfileDraft draft)
    {
        PersonaLookSaveResult result = new PersonaProfileStore(personaStore.PersonasDirectory, Path.Combine(AppContext.BaseDirectory, "Assets", "Personas"))
            .Save(personaId, draft, message => sessionLog.Append(message));
        if (!result.Succeeded) return result;
        sessionLog.Append($"PersonaProfile saved for '{personaId}'.");
        if (string.Equals(personaId, activePersonaId, StringComparison.Ordinal))
        {
            // The chat shows the new name at once; the AI gets the new text with the next session.start.
            // Re-reading the snapshot redraws the history and drops queued input, so not while a reply is pending.
            if (personaViewState is not null && !agentCoordinator.HasPendingDialogue)
                ApplyPersonaSnapshot(personaViewState.LoadPersona(personaId), announceSwitch: false);
            agentCoordinator.ReloadPersona(personaId);
        }
        NotifyModelsPersonasChanged();
        return result;
    }

    private void ApplyPersonaLook(string personaId)
    {
        PersonaLookSpec look = PersonaLookParser.Load(
            personaId,
            personaStore.PersonasDirectory,
            Path.Combine(AppContext.BaseDirectory, "Assets", "Personas"),
            message => sessionLog.Append("PersonaLook " + message));

        ResourceDictionary resources = Application.Current.Resources;
        foreach (string key in PersonaLookKeys) resources.Remove(key);

        if (look.Gold is { } gold)
        {
            resources["SereneGoldBrush"] = Gradient(gold, new Point(0, 0), new Point(1, 1));
            resources["SereneGoldLineBrush"] = Gradient(gold, new Point(0, 0), new Point(1, 1));
        }
        if (look.Background is { } background) resources["SereneMainBackgroundBrush"] = Gradient(background, new Point(0, 0), new Point(1, 1));
        if (look.Sidebar is { } sidebar) resources["SereneSidebarBackgroundBrush"] = Gradient(sidebar, new Point(0, 0), new Point(0.6, 1));
        if (look.Band is { } band) resources["SereneBandBackgroundBrush"] = Solid(band);
        if (look.Outer is { } outer) resources["SereneOuterBackgroundBrush"] = Solid(outer);
        if (TryGeometry(look.PowerIcon) is { } power) resources["IconPowerStroke"] = power;
        if (TryGeometry(look.ChatIcon) is { } chat) resources["IconChatStroke"] = chat;
        if (TryGeometry(look.SettingsIcon) is { } gear)
        {
            resources["IconGearFill"] = Geometry.Empty;
            resources["IconGearStroke"] = gear;
        }

        ImageSource? face = LoadLookImage(look.FacePath);
        if (face is not null)
        {
            resources["SerenePersonaFace"] = face;
            resources["SerenePersonaFaceVisibility"] = Visibility.Visible;
        }

        ImageSource? backgroundImage = LoadLookImage(look.BackgroundImagePath);
        PersonaBackgroundImage.Source = backgroundImage;
        PersonaBackgroundImage.Opacity = look.BackgroundOpacity;
        PersonaBackgroundImage.Visibility = backgroundImage is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static Brush Gradient(IReadOnlyList<string> colors, Point start, Point end)
    {
        if (colors.Count == 1) return Solid(colors[0]);
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        for (int i = 0; i < colors.Count; i++)
            brush.GradientStops.Add(new GradientStop(Parse(colors[i]), (double)i / (colors.Count - 1)));
        brush.Freeze();
        return brush;
    }

    private static Brush Solid(string color)
    {
        var brush = new SolidColorBrush(Parse(color));
        brush.Freeze();
        return brush;
    }

    private static Color Parse(string color) => (Color)ColorConverter.ConvertFromString(color);

    private Geometry? TryGeometry(string? data)
    {
        if (data is null) return null;
        try
        {
            Geometry geometry = Geometry.Parse(data);
            geometry.Freeze();
            return geometry;
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            sessionLog.Append($"PersonaLook an icon path could not be read ({ex.GetType().Name}); kept the default.");
            return null;
        }
    }

    private ImageSource? LoadLookImage(string? path)
    {
        if (path is null) return null;
        try
        {
            BitmapFrame frame = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UriFormatException or ArgumentException or UnauthorizedAccessException or FileFormatException)
        {
            sessionLog.Append($"PersonaLook an image could not be loaded ({ex.GetType().Name}).");
            return null;
        }
    }
}
