#nullable disable
using System;
using Serene.Shared.Contract;

namespace Serene.Display
{
    public enum DisplayMode
    {
        Room,
        Wallpaper,
        Mascot
    }

    // How the renderer knows the display mode it starts in. No Unity types: the desktop tests check the same flags.
    // The mode can change while the renderer runs (display.set over Pipe B); the flags only choose the first one.
    public static class DisplayLaunchOptions
    {
        public const string ModeFlag = "-serene-display";
        public const string AutoMascotFlag = "-serene-auto-mascot";
        // Older Serene builds started mascot mode with this flag alone.
        public const string LegacyMascotFlag = "-serene-mascot";
        public const string EnvironmentVariable = "SERENE_RENDER_MODE";

        // "-serene-display <room|wallpaper|mascot>"; then the legacy flag; then the environment variable; else room.
        public static DisplayMode DetectMode(string[] args, string environmentValue)
        {
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], ModeFlag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length &&
                        TryParse(args[i + 1], out DisplayMode mode))
                        return mode;
                }
                foreach (string arg in args)
                    if (string.Equals(arg, LegacyMascotFlag, StringComparison.OrdinalIgnoreCase)) return DisplayMode.Mascot;
            }
            return TryParse(environmentValue, out DisplayMode fromEnvironment) ? fromEnvironment : DisplayMode.Room;
        }

        // "-serene-auto-mascot 0" turns the automatic switch off; it is on when the flag is missing.
        public static bool DetectAutoMascot(string[] args)
        {
            if (args == null) return true;
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], AutoMascotFlag, StringComparison.OrdinalIgnoreCase))
                    return args[i + 1] != "0";
            return true;
        }

        public static bool TryParse(string value, out DisplayMode mode)
        {
            switch (value?.Trim().ToLowerInvariant())
            {
                case DisplayModes.Room: mode = DisplayMode.Room; return true;
                case DisplayModes.Wallpaper: mode = DisplayMode.Wallpaper; return true;
                case DisplayModes.Mascot: mode = DisplayMode.Mascot; return true;
                default: mode = DisplayMode.Room; return false;
            }
        }

        public static string Name(DisplayMode mode) => mode switch
        {
            DisplayMode.Wallpaper => DisplayModes.Wallpaper,
            DisplayMode.Mascot => DisplayModes.Mascot,
            _ => DisplayModes.Room
        };
    }
}
