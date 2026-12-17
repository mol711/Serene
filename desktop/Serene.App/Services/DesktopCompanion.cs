#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace Serene.Desktop;

// Rules of the small desktop companions (2026-12-17): the greeting when the 3D is ready, the text editor opened from
// the papers on the desk, and the pomodoro cycle of the timer window. No WPF here, so the regression tests run them.

// Which greeting the character says when the 3D is ready, by the hour it was started (local time).
//   06:00-11:59 morning, 12:00-17:59 day, 18:00-05:59 evening.
internal enum GreetingTime { Morning, Day, Evening }

internal static class CompanionGreeting
{
    public static GreetingTime For(DateTime localTime) => localTime.Hour switch
    {
        >= 6 and < 12 => GreetingTime.Morning,
        >= 12 and < 18 => GreetingTime.Day,
        _ => GreetingTime.Evening
    };

    public static string Text(GreetingTime time, SettingsStrings strings) => time switch
    {
        GreetingTime.Morning => strings.CompanionGreetingMorning,
        GreetingTime.Day => strings.CompanionGreetingDay,
        _ => strings.CompanionGreetingEvening
    };
}

// The text editor of resident.textEditor: a URI (obsidian://open, the default), a program on PATH (notepad), or a
// full path of a program or document, optionally in quotes and followed by arguments.
internal static class TextEditorLauncher
{
    public const string Default = "obsidian://open";

    public static string Normalize(string? command) =>
        string.IsNullOrWhiteSpace(command) ? Default : command.Trim();

    // "C:\Program Files\x\x.exe" --new  ->  (C:\Program Files\x\x.exe, --new). Without quotes the whole text is the
    // file (a path with spaces, a URI or a program name), with no arguments.
    public static (string File, string Arguments) Split(string? command)
    {
        string text = Normalize(command);
        if (text.StartsWith('"'))
        {
            int end = text.IndexOf('"', 1);
            if (end > 1) return (text[1..end], text[(end + 1)..].Trim());
            return (text.Trim('"'), "");
        }
        return (text, "");
    }

    // Shell execute: URIs go to the app registered for them, documents to their app. Null when it started, else
    // the reason (no app for obsidian://, file not found).
    public static string? TryStart(string? command)
    {
        (string file, string arguments) = Split(command);
        try
        {
            using Process? started = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true });
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException or ArgumentException)
        {
            return ex.Message;
        }
    }
}

internal enum PomodoroPhase { Work, ShortBreak, LongBreak }

// The pomodoro cycle: work, short break, work, ... and a long break after every LongBreakEvery-th work.
internal sealed class PomodoroCycle
{
    public const int DefaultWorkMinutes = 25;
    public const int DefaultShortBreakMinutes = 5;
    public const int DefaultLongBreakMinutes = 15;
    public const int LongBreakEvery = 4;

    public int WorkMinutes { get; set; } = DefaultWorkMinutes;
    public int ShortBreakMinutes { get; set; } = DefaultShortBreakMinutes;
    public int LongBreakMinutes { get; set; } = DefaultLongBreakMinutes;

    public PomodoroPhase Phase { get; private set; } = PomodoroPhase.Work;
    // Work phases finished since the cycle was reset.
    public int CompletedWorks { get; private set; }

    public TimeSpan PhaseLength => TimeSpan.FromMinutes(Phase switch
    {
        PomodoroPhase.Work => Clamp(WorkMinutes),
        PomodoroPhase.ShortBreak => Clamp(ShortBreakMinutes),
        _ => Clamp(LongBreakMinutes)
    });

    // The current phase ended (its time ran out, or the user skipped it): move to the next one and return it.
    public PomodoroPhase Advance()
    {
        if (Phase == PomodoroPhase.Work)
        {
            CompletedWorks++;
            Phase = CompletedWorks % LongBreakEvery == 0 ? PomodoroPhase.LongBreak : PomodoroPhase.ShortBreak;
        }
        else
        {
            Phase = PomodoroPhase.Work;
        }
        return Phase;
    }

    public void Reset()
    {
        Phase = PomodoroPhase.Work;
        CompletedWorks = 0;
    }

    public static int Clamp(int minutes) => Math.Clamp(minutes, 1, 180);
}

// A countdown or count-up that can be paused, driven by the wall clock (the window's timer only redraws it).
internal sealed class RunningClock
{
    private TimeSpan banked;
    private DateTime? startedAt;

    public bool IsRunning => startedAt is not null;

    public TimeSpan Elapsed(DateTime now) => banked + (startedAt is DateTime s ? now - s : TimeSpan.Zero);

    public void Start(DateTime now) => startedAt ??= now;

    public void Pause(DateTime now)
    {
        if (startedAt is not DateTime s) return;
        banked += now - s;
        startedAt = null;
    }

    public void Reset()
    {
        banked = TimeSpan.Zero;
        startedAt = null;
    }

    // Left of a countdown of the given length (never below zero).
    public TimeSpan Remaining(TimeSpan length, DateTime now)
    {
        TimeSpan left = length - Elapsed(now);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    // mm:ss, or h:mm:ss from an hour; a countdown shows the seconds rounded up so it reads 00:00 only at the end.
    public static string Format(TimeSpan value, bool roundUp)
    {
        double seconds = roundUp ? Math.Ceiling(value.TotalSeconds) : Math.Floor(value.TotalSeconds);
        var whole = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return whole.TotalHours >= 1
            ? $"{(int)whole.TotalHours}:{whole.Minutes:00}:{whole.Seconds:00}"
            : $"{whole.Minutes:00}:{whole.Seconds:00}";
    }
}
