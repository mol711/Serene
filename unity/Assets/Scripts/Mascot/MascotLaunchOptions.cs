#nullable disable
using System;

namespace Serene.Mascot
{
    // How the renderer knows it runs in mascot mode. No Unity types: the desktop tests check the same flag.
    public static class MascotLaunchOptions
    {
        public const string CommandLineFlag = "-serene-mascot";
        public const string EnvironmentVariable = "SERENE_RENDER_MODE";
        public const string EnvironmentValue = "mascot";

        public static bool Detect(string[] args, string environmentValue)
        {
            if (args != null)
                foreach (string arg in args)
                    if (string.Equals(arg, CommandLineFlag, StringComparison.OrdinalIgnoreCase)) return true;
            return string.Equals(environmentValue, EnvironmentValue, StringComparison.OrdinalIgnoreCase);
        }
    }
}
