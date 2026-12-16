using System.Globalization;

namespace Nosedive.Core.Brain;

/// <summary>An on-device speech-to-text model the brain can download (src/freefall/audio/local_speech.py).</summary>
public sealed record SpeechModelInfo(string Spec, string Name, int SizeMb, string Languages)
{
    public string Describe() => string.Create(CultureInfo.InvariantCulture, $"{Name}: {Languages}, {SizeMb} MB");
}

/// <summary>What the brain's <c>freefall speech-model</c> command reported.</summary>
public enum SpeechModelState
{
    Unknown,
    Ready,
    Missing,
    NeedsRuntime,
    WrongPython,
}

/// <summary>
/// Settings → Voice → Download: the commands that set up on-device speech-to-text, and how to read
/// their output. With <c>uv</c> it first makes the brain's environment Python 3.13 with the
/// <c>local-stt</c> extra (the speech engine has wheels for 3.12 and 3.13 only), then runs
/// <c>freefall speech-model install</c>, which prints <c>progress 0.42</c> lines and then
/// <c>ready</c> or <c>error &lt;why&gt;</c>. Downloads are pinned and SHA-256 checked by the brain.
/// </summary>
public static class SpeechModels
{
    public const string SpeechPython = "3.13";

    public static readonly IReadOnlyList<SpeechModelInfo> All =
    [
        new("parakeet:v3", "Parakeet v3", 670, "25 European languages, English and French included; the most accurate"),
        new("whisper:small", "Whisper small", 250, "99 languages, Arabic included; weaker on single words"),
        new("whisper:turbo", "Whisper turbo", 1085, "99 languages, Arabic included; better than small, slower"),
        new("canary:180m-flash", "Canary 180M flash", 582, "English, German, Spanish, French"),
    ];

    public static SpeechModelInfo? Find(string spec) => All.FirstOrDefault(m => m.Spec == spec);

    public static bool UsesUv(string executable) =>
        Path.GetFileNameWithoutExtension(executable.Replace('\\', '/')).Equals("uv", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <c>uv sync</c> into Python 3.13 with the speech engine. uv replaces the environment when it
    /// is another Python. Must not run while the brain runs from that environment.
    /// </summary>
    public static IReadOnlyList<string> PrepareArguments() =>
        ["sync", "--frozen", "--no-dev", "--inexact", "--extra", "local-stt", "--python", SpeechPython];

    /// <summary>The <c>freefall speech-model</c> command, through uv or the configured executable.</summary>
    public static IReadOnlyList<string> ModelArguments(string executable, string action, string spec)
    {
        var tail = new[] { "speech-model", action, spec };
        if (UsesUv(executable))
        {
            // No --extra: uv run never removes packages, and naming it here would make a status
            // check download the engine. PrepareArguments installs it on purpose.
            return ["run", "--frozen", "--no-dev", "freefall", .. tail];
        }

        var exe = Path.GetFileNameWithoutExtension(executable.Replace('\\', '/')).ToLowerInvariant();
        return exe.StartsWith("python", StringComparison.Ordinal) ? ["-I", "-m", "freefall", .. tail] : tail;
    }

    /// <summary>One line of <c>speech-model install</c>: a fraction 0..1, or done (with an error or null).</summary>
    public static (double? Progress, bool Done, string? Error) ParseInstallLine(string line)
    {
        line = line.Trim();
        if (line.StartsWith("progress ", StringComparison.Ordinal) &&
            double.TryParse(line.AsSpan(9), NumberStyles.Float, CultureInfo.InvariantCulture, out var p))
        {
            return (Math.Clamp(p, 0, 1), false, null);
        }

        if (line == "ready")
        {
            return (1, true, null);
        }

        return line.StartsWith("error ", StringComparison.Ordinal) ? (null, true, Friendly(line[6..])) : (null, false, null);
    }

    /// <summary>The state of <paramref name="spec"/> from the whole output of <c>speech-model status</c>.</summary>
    public static SpeechModelState ParseStatus(IEnumerable<string> lines, string spec)
    {
        var state = SpeechModelState.Unknown;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line == "unavailable")
            {
                return SpeechModelState.WrongPython;
            }

            if (line == "needs-runtime")
            {
                state = SpeechModelState.NeedsRuntime;
            }
            else if (line == spec + " ready" && state != SpeechModelState.NeedsRuntime)
            {
                state = SpeechModelState.Ready;
            }
            else if (line == spec + " missing" && state != SpeechModelState.NeedsRuntime)
            {
                state = SpeechModelState.Missing;
            }
        }

        return state;
    }

    /// <summary>The brain's messages point at the Mac build (<c>make app</c>); on Windows the Download button does it.</summary>
    public static string Friendly(string brainError) =>
        brainError.Contains("make app", StringComparison.Ordinal)
            ? "The speech engine isn't set up in the brain yet. Click Download again to set it up."
            : brainError;
}
