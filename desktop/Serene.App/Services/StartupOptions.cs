#nullable enable
namespace Serene.Desktop;

// Command-line options of Serene.App.
// --startup: launched by Windows at sign-in; start hidden in the notification area.
internal sealed record StartupOptions(bool StartHidden)
{
    public const string StartupArgument = "--startup";

    public static StartupOptions Parse(IReadOnlyList<string>? args)
    {
        bool startHidden = args?.Any(a => string.Equals(a?.Trim(), StartupArgument, StringComparison.OrdinalIgnoreCase)) == true;
        return new StartupOptions(startHidden);
    }
}
