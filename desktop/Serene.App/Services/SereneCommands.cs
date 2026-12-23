#nullable enable
using System.Windows.Input;

namespace Serene.Desktop;

// Commands used from shared templates (Themes/Chat.xaml), handled by MainWindow.
internal static class SereneCommands
{
    // F2-3: a message's context menu → branch a side conversation that quotes it. Text is set from Chat.ja.json.
    public static readonly RoutedUICommand BranchFromMessage = new("ここから分岐", nameof(BranchFromMessage), typeof(SereneCommands));
}
