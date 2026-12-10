#nullable enable

namespace Serene.Agent.Core;

// Selects between A5's LlmDialogueResponder (default) and A4's DummyDialogueResponder (SERENE_AGENT_DUMMY=1).
public static class DialogueResponderFactory
{
    public const string DummyEnvironmentVariable = "SERENE_AGENT_DUMMY";

    public static bool IsDummyModeEnabled() =>
        IsDummyModeEnabled(Environment.GetEnvironmentVariable(DummyEnvironmentVariable));

    public static bool IsDummyModeEnabled(string? value)
    {
        string? trimmed = value?.Trim();
        return string.Equals(trimmed, "1", StringComparison.Ordinal) ||
               string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase);
    }

    public static IDialogueResponder CreateFromEnvironment(Action<string>? log = null, Func<DateTimeOffset>? localClock = null)
    {
        if (IsDummyModeEnabled())
        {
            log?.Invoke("SERENE_AGENT_DUMMY enabled; using DummyDialogueResponder.");
            return new DummyDialogueResponder();
        }
        return new LlmDialogueResponder(log: log, localClock: localClock);
    }
}
