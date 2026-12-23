#nullable enable
namespace Serene.Desktop;

// Values under HKCU\Software\Microsoft\Windows\CurrentVersion\Run (abstracted for tests).
internal interface IRunKeyStore
{
    string? GetValue(string name);
    void SetValue(string name, string value);
    void DeleteValue(string name);
}

// Registers Serene to start when the user signs in to Windows.
// The command is "<exe path>" --startup. Because the ZIP distribution can be moved, Serene checks the
// registered path on every start and rewrites it when it points somewhere else (RepairIfMoved).
internal sealed class AutostartRegistration
{
    public const string ValueName = "Serene";

    private readonly IRunKeyStore store;
    private readonly string executablePath;

    public AutostartRegistration(IRunKeyStore store, string executablePath)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        if (string.IsNullOrWhiteSpace(executablePath)) throw new ArgumentException("Executable path is required.", nameof(executablePath));
        this.executablePath = executablePath;
    }

    public string Command => BuildCommand(executablePath);

    public static string BuildCommand(string executablePath) =>
        $"\"{executablePath}\" {StartupOptions.StartupArgument}";

    // Extracts the executable path from a Run command ("path" args, or path args without quotes).
    public static string? ParseExecutablePath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string text = command.Trim();
        if (text.StartsWith('"'))
        {
            int end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : null;
        }
        int space = text.IndexOf(' ');
        return space < 0 ? text : text[..space];
    }

    public bool IsEnabled => !string.IsNullOrWhiteSpace(store.GetValue(ValueName));

    public void Enable() => store.SetValue(ValueName, Command);

    public void Disable()
    {
        if (store.GetValue(ValueName) is not null) store.DeleteValue(ValueName);
    }

    // Returns true when an existing registration pointed at another path (or had other arguments) and was rewritten.
    public bool RepairIfMoved()
    {
        string? current = store.GetValue(ValueName);
        if (string.IsNullOrWhiteSpace(current)) return false;
        if (string.Equals(current.Trim(), Command, StringComparison.OrdinalIgnoreCase)) return false;
        store.SetValue(ValueName, Command);
        return true;
    }
}
