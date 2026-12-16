using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nosedive.Windows.Settings;

public enum CaptureScopeKind
{
    PrimaryMonitor,
    Monitor,
    AllMonitors,
    AppWindow,
}

/// <summary>
/// User settings, saved as JSON in %APPDATA%\Nosedive\settings.json. Never holds a key:
/// API keys live in Windows Credential Manager (<see cref="Security.CredentialStore"/>).
/// </summary>
public sealed record AppSettings
{
    /// <summary><c>vendor:model</c>; the Demo by default so the first run needs no key and no network.</summary>
    public string Provider { get; init; } = "fake:demo";

    /// <summary>Start a brain process ourselves (true) or connect to one already running at <see cref="BrainPort"/>.</summary>
    public bool ManageBrain { get; init; } = true;

    /// <summary><c>uv</c> (run in the checkout), <c>freefall</c> on PATH, or a full path to python.exe.</summary>
    public string BrainExecutable { get; init; } = "uv";

    /// <summary>The Nosedive checkout (where pyproject.toml is) when using uv.</summary>
    public string? BrainWorkingDirectory { get; init; }

    public int BrainPort { get; init; } = 8765;

    public CaptureScopeKind CaptureScope { get; init; } = CaptureScopeKind.PrimaryMonitor;

    public uint MonitorId { get; init; } = 1;

    /// <summary>Process name for <see cref="CaptureScopeKind.AppWindow"/> (e.g. <c>notepad</c>).</summary>
    public string? AppProcessName { get; init; }

    public double MaxFramesPerSecond { get; init; } = 2;

    public int MaxFrameLongEdge { get; init; } = 1920;

    /// <summary>
    /// Saved, but the app starts every launch in dry-run anyway (see <see cref="AppController"/>);
    /// a live mode has to be switched on for each session.
    /// </summary>
    public bool DryRun { get; init; } = true;

    /// <summary>Seconds the confirmation dialog waits before answering no (5 to 60). There is no "off".</summary>
    public int ConfirmTimeoutSeconds { get; init; } = 10;

    /// <summary>Push-to-talk: Ctrl+Alt+Space by default (MOD_CONTROL | MOD_ALT, VK_SPACE).</summary>
    public uint PushToTalkModifiers { get; init; } = 0x0002 | 0x0001;

    public uint PushToTalkKey { get; init; } = 0x20;

    public bool Voice { get; init; } = true;

    /// <summary>
    /// Speech-to-text for push-to-talk: a model on this PC (<c>parakeet:v3</c>, <c>whisper:turbo</c>, …,
    /// free, the audio stays here) or <c>openai:gpt-4o-mini-transcribe</c> (needs an OpenAI key).
    /// </summary>
    public string SpeechToText { get; init; } = "parakeet:v3";

    /// <summary>
    /// Hands-free: the microphone stays open while connected; speech is transcribed on this PC and
    /// only "&lt;wake word&gt;, …" (or a follow-up within a minute) becomes a request. Only with an
    /// on-device speech model, so room audio never leaves the PC.
    /// </summary>
    public bool HandsFree { get; init; } = true;

    public string WakeWord { get; init; } = "Nosedive";

    /// <summary>The user was asked what to call the assistant (once; Settings → Voice changes it later).</summary>
    public bool NameChosen { get; init; }

    /// <summary>The first-run setup (name, model, voice, a dry-run test) was finished or skipped.</summary>
    public bool SetupDone { get; init; }
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Nosedive");

    public static string FilePath => Path.Combine(Folder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return Sanitize(JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options) ?? new AppSettings());
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // A broken file falls back to safe defaults rather than blocking startup.
        }

        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Folder);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Sanitize(settings), Options));
        File.Move(tmp, FilePath, overwrite: true);
    }

    private static AppSettings Sanitize(AppSettings s) => s with
    {
        ConfirmTimeoutSeconds = Math.Clamp(s.ConfirmTimeoutSeconds, 5, 60),
        MaxFramesPerSecond = Math.Clamp(s.MaxFramesPerSecond, 0.2, 10),
        MaxFrameLongEdge = Math.Clamp(s.MaxFrameLongEdge, 640, 3840),
        BrainPort = s.BrainPort is > 1024 and < 65536 ? s.BrainPort : 8765,
    };
}
