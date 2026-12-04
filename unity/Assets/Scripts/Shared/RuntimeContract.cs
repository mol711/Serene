#nullable disable
using System;

namespace Serene.Shared
{
    // Single source for the desktop app and Unity (linked by the desktop csproj).
    public static class RuntimeContract
    {
        public const string ApplicationName = "Serene";
        // Pipe B (message-contract 3.1): fixed, because Lively starts Unity in wallpaper mode and cannot pass arguments.
        public const string DefaultPipeName = "Serene.Runtime";
        public const string PipeNameEnvironmentVariable = "SERENE_PIPE_NAME";

        public static string ResolvePipeName(string configuredName = null)
        {
            string environmentName = Environment.GetEnvironmentVariable(PipeNameEnvironmentVariable);
            return !string.IsNullOrWhiteSpace(environmentName) ? environmentName :
                !string.IsNullOrWhiteSpace(configuredName) ? configuredName : DefaultPipeName;
        }
    }
}
