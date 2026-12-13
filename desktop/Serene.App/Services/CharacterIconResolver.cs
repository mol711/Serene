#nullable enable
using System.IO;
using Serene.Characters;

namespace Serene.Desktop;

// Picks the app icon (tray and windows).
// 1. The model on screen is an added VRM with its own icon: <settings>/characters/<modelId>.ico.
// 2. Otherwise the selected AI persona's icon: <settings>/personas/<personaId>/icon.ico (the user's),
//    then Assets/Personas/<personaId>/icon.ico (bundled).
// 3. Otherwise none: the app's default icon.
internal static class CharacterIconResolver
{
    public const string PersonaIconFileName = "icon.ico";
    public const string ModelIconExtension = ".ico";

    // While 3D is connected: the model it shows. Otherwise: the model 3D will start with
    // (the startup model, else the default "mogana", as CharacterStartupModelSelector does).
    public static string? ChooseModelId(bool unityConnected, string? activeModelId, string? startupModelId)
    {
        string? active = Normalize(activeModelId);
        if (unityConnected && active is not null) return active;
        return Normalize(startupModelId) ?? CharacterStartupModelSelector.DefaultFallbackModelId;
    }

    public static string? ResolveIconPath(
        string? modelId,
        string? personaId,
        string charactersDirectory,
        string userPersonasDirectory,
        string? bundledPersonasDirectory)
    {
        string? modelIcon = ModelIconPath(charactersDirectory, modelId);
        if (modelIcon is not null && File.Exists(modelIcon)) return modelIcon;

        string? persona = Normalize(personaId);
        if (persona is null || !PersonaStore.IsValidPersonaId(persona)) return null;
        string userIcon = Path.Combine(userPersonasDirectory, persona, PersonaIconFileName);
        if (File.Exists(userIcon)) return userIcon;
        if (string.IsNullOrEmpty(bundledPersonasDirectory)) return null;
        string bundledIcon = Path.Combine(bundledPersonasDirectory, persona, PersonaIconFileName);
        return File.Exists(bundledIcon) ? bundledIcon : null;
    }

    // Where an added VRM's own icon lives (whether or not it exists); null for an invalid ID.
    public static string? ModelIconPath(string charactersDirectory, string? modelId)
    {
        string? id = Normalize(modelId);
        if (id is null || !CharacterModelId.IsValid(id)) return null;
        return Path.Combine(charactersDirectory, id + ModelIconExtension);
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
