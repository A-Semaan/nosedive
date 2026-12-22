using System.Globalization;
using System.Text;
using System.Text.Json;
using Nosedive.Core.Brain;
using Nosedive.Core.Logging;
using Nosedive.Core.Protocol;
using Nosedive.Windows.Security;
using Nosedive.Windows.Settings;
using Nosedive.Windows.Shell;

namespace Nosedive.Windows.Ui;

/// <summary>
/// The methods the React interface can call (ui/src/host.ts). Settings are checked here exactly as
/// the old Settings window did; anything that acts goes through <see cref="AppController"/>, so the
/// safety rules (dry run first, native confirmations, Esc twice) stay in native code.
/// </summary>
internal sealed class UiApi
{
    private readonly AppController _app;
    private readonly WebBridge _bridge;
    private CancellationTokenSource? _download;

    public UiApi(AppController app, WebBridge bridge)
    {
        _app = app;
        _bridge = bridge;
    }

    public static AppSettings ToUi(AppSettings settings) => settings;

    public static UiActivity ToUi(TrafficEntry e) => new(
        e.Time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
        e.Direction switch
        {
            TrafficDirection.ToBrain => "toBrain",
            TrafficDirection.FromBrain => "fromBrain",
            _ => "local",
        },
        e.Kind,
        e.Direction == TrafficDirection.ToBrain ? e.Destination : "",
        e.Summary,
        e.Bytes);

    public void Register()
    {
        var b = _bridge;
        b.Register("app.init", _ => new
        {
            version = typeof(AppController).Assembly.GetName().Version?.ToString(3) ?? "0.1.0",
            settings = ToUi(_app.Settings),
            status = _app.Main?.Status,
            feed = _app.Main?.Feed,
        });

        b.Register("session.connect", async _ =>
        {
            await _app.ConnectAsync();
            return null;
        });
        b.Register("session.stop", _ => _app.Stop("stopped from the app"));
        b.Register("session.send", a => _app.SubmitText(a.Str("text").Trim()));
        b.Register("session.setMode", a => ModeName(_app.SetMode(ParseMode(a.Str("mode")))));
        b.Register("session.mute", a => _app.SetListeningMuted(a.Bool("muted")));

        b.Register("settings.save", a => Save(a));
        b.Register("settings.keyState", a => KeyState(a.Str("provider")));

        b.Register("account.state", _ => new { signedIn = ChatGptSignIn.IsSignedIn });
        b.Register("account.signIn", async _ =>
        {
            await ChatGptSignIn.SignInAsync(CancellationToken.None);
            _app.Main?.Activate();
            return new { signedIn = ChatGptSignIn.IsSignedIn };
        });
        b.Register("account.signOut", async _ =>
        {
            await ChatGptSignIn.SignOutAsync();
            if (_app.Settings.Provider.StartsWith("chatgpt-account", StringComparison.OrdinalIgnoreCase))
            {
                _app.ApplySettings(_app.Settings with { Provider = "fake:demo" });
            }

            return new { signedIn = ChatGptSignIn.IsSignedIn };
        });

        b.Register("codex.status", async _ =>
        {
            var state = await CodexCli.StatusAsync(CancellationToken.None);
            var text = state switch
            {
                CodexSignIn.NotInstalled => "Needs OpenAI's Codex CLI: " + CodexCli.InstallCommand,
                CodexSignIn.ChatGpt => "Codex is signed in with ChatGPT. This uses that sign-in.",
                CodexSignIn.ApiKey => "Codex is signed in with an API key, not ChatGPT. Sign in again to use your plan.",
                CodexSignIn.SignedOut => "Not signed in. Uses your ChatGPT plan, no API key.",
                _ => "Couldn't read the Codex sign-in state.",
            };
            return (object?)new { state = state.ToString(), text };
        });
        b.Register("codex.login", _ =>
        {
            if (CodexCli.Find() is null)
            {
                throw new UiException("Install the Codex CLI first (needs Node.js): " + CodexCli.InstallCommand);
            }

            CodexCli.StartLogin();
            return "Finish the sign-in in your browser, then come back here.";
        });

        b.Register("speech.status", async a => (object?)await SpeechStatusAsync(a.Str("spec")));
        b.Register("speech.download", async a => await DownloadAsync(a.Str("spec")));
        b.Register("speech.cancel", _ => _download?.Cancel());

        b.Register("hotkey.list", a => Hotkeys(a.UInt("modifiers"), a.UInt("key")));
        b.Register("hotkey.check", a =>
        {
            var (m, k) = (a.UInt("modifiers"), a.UInt("key"));
            return new { label = HotkeyNames.Describe(m, k), free = _app.HotkeyAvailable(m, k), problem = HotkeyNames.Problem(m, k) };
        });

        b.Register("activity.snapshot", _ => _app.Log.Snapshot().Select(ToUi).ToList());
        b.Register("about.text", _ => AboutText());

        b.Register("name.set", a =>
        {
            var name = CheckName(a.Str("name"));
            _app.Rename(name);
        });
        b.Register("setup.finish", a =>
        {
            var name = a.Str("name").Trim();
            if (name.Length > 0)
            {
                _app.Rename(CheckName(name));
            }

            _app.ApplySettings(_app.Settings with { SetupDone = true, NameChosen = true });
            return ToUi(_app.Settings);
        });
        b.Register("setup.test", async _ =>
        {
            await _app.RunDryRunTestAsync();
            return null;
        });
    }

    // ---------------------------------------------------------------- settings

    private AppSettings Save(JsonElement args)
    {
        var original = _app.Settings;
        var incoming = args.Obj("settings") is { } s ? s.Deserialize<AppSettings>(WebBridge.Json) : null;
        if (incoming is null)
        {
            throw new UiException("Nothing to save.");
        }

        if (!ProviderSpec.TryParse(incoming.Provider, out var spec, out var error) || spec is null)
        {
            throw new UiException(error ?? "Model is vendor:model, for example openai:gpt-5.2.");
        }

        if (incoming.BrainPort is <= 1024 or >= 65536)
        {
            throw new UiException("The port is a number from 1025 to 65535.");
        }

        if (incoming.CaptureScope == CaptureScopeKind.Monitor && incoming.MonitorId < 1)
        {
            throw new UiException("Enter the monitor number (1 is the primary).");
        }

        var app = incoming.AppProcessName?.Trim() ?? "";
        if (incoming.CaptureScope == CaptureScopeKind.AppWindow && app.Length == 0)
        {
            throw new UiException("Enter the app's process name, for example notepad.");
        }

        var keysChanged = incoming.PushToTalkModifiers != original.PushToTalkModifiers || incoming.PushToTalkKey != original.PushToTalkKey;
        if (keysChanged && !_app.HotkeyAvailable(incoming.PushToTalkModifiers, incoming.PushToTalkKey))
        {
            throw new UiException($"{HotkeyNames.Describe(incoming.PushToTalkModifiers, incoming.PushToTalkKey)} is taken by another app. Pick other push-to-talk keys.");
        }

        var speech = incoming.SpeechToText?.Trim() ?? "";
        if (speech.Length == 0 || !speech.Contains(':', StringComparison.Ordinal))
        {
            throw new UiException("Speech-to-text is vendor:model, for example parakeet:v3.");
        }

        var wakeWord = incoming.WakeWord?.Trim() ?? "";
        if (incoming.HandsFree && (wakeWord.Length is 0 or > 40 || !wakeWord.Any(char.IsLetter)))
        {
            throw new UiException("Give it a name to answer to, for example Nosedive.");
        }

        if (wakeWord.Length == 0)
        {
            wakeWord = original.WakeWord;
        }

        var key = args.Str("apiKey");
        if (key.Length > 0)
        {
            if (!spec.NeedsApiKey)
            {
                throw new UiException("This model doesn't use a key.");
            }

            CredentialStore.Save(spec.Vendor, key.Trim());
        }

        var result = original with
        {
            Provider = spec.ToString(),
            ManageBrain = incoming.ManageBrain,
            BrainExecutable = string.IsNullOrWhiteSpace(incoming.BrainExecutable) ? "uv" : incoming.BrainExecutable.Trim(),
            BrainWorkingDirectory = string.IsNullOrWhiteSpace(incoming.BrainWorkingDirectory) ? null : incoming.BrainWorkingDirectory.Trim(),
            BrainPort = incoming.BrainPort,
            CaptureScope = incoming.CaptureScope,
            MonitorId = incoming.CaptureScope == CaptureScopeKind.Monitor ? incoming.MonitorId : original.MonitorId,
            AppProcessName = incoming.CaptureScope == CaptureScopeKind.AppWindow ? app : original.AppProcessName,
            MaxFramesPerSecond = incoming.MaxFramesPerSecond,
            ConfirmTimeoutSeconds = incoming.ConfirmTimeoutSeconds,
            PushToTalkModifiers = incoming.PushToTalkModifiers,
            PushToTalkKey = incoming.PushToTalkKey,
            SpeechToText = speech,
            HandsFree = incoming.HandsFree,
            WakeWord = wakeWord,
            NameChosen = original.NameChosen || wakeWord != original.WakeWord,
        };
        _app.ApplySettings(result);
        return ToUi(_app.Settings);
    }

    private static string KeyState(string provider)
    {
        if (!ProviderSpec.TryParse(provider, out var spec, out _) || spec is null)
        {
            return "";
        }

        return !spec.NeedsApiKey
            ? "This model needs no key."
            : CredentialStore.Exists(spec.Vendor)
                ? $"A {spec.Vendor} key is stored in Windows Credential Manager. Paste a new one to replace it."
                : $"No {spec.Vendor} key stored yet. It is saved in Windows Credential Manager, never in a file.";
    }

    private static string CheckName(string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 40 || !name.Any(char.IsLetter))
        {
            throw new UiException("Give it a name, for example Nova.");
        }

        return name;
    }

    private List<UiHotkey> Hotkeys(uint modifiers, uint key)
    {
        var list = HotkeyNames.Presets.ToList();
        if (key != 0 && !list.Contains((modifiers, key)))
        {
            list.Insert(0, (modifiers, key));
        }

        return list.Select(h => new UiHotkey(h.Modifiers, h.Key, HotkeyNames.Describe(h.Modifiers, h.Key), _app.HotkeyAvailable(h.Modifiers, h.Key))).ToList();
    }

    // ---------------------------------------------------------------- speech

    private async Task<UiSpeechState> SpeechStatusAsync(string spec)
    {
        if (SpeechModels.Find(spec) is not { } model)
        {
            return new UiSpeechState(false, false, spec.StartsWith("openai:", StringComparison.Ordinal) ? "Uses your OpenAI API key (stored with an openai: model)." : "");
        }

        var s = _app.Settings;
        var state = await SpeechSetup.StatusAsync(s.BrainExecutable, s.BrainWorkingDirectory, spec, CancellationToken.None);
        return state == SpeechModelState.Ready
            ? new UiSpeechState(true, true, $"{model.Name} is installed. Voice runs on this PC.")
            : new UiSpeechState(true, false, model.Describe() + (state == SpeechModelState.Missing ? ". Not downloaded yet." : ". Download sets up the speech engine too."));
    }

    private async Task<object?> DownloadAsync(string spec)
    {
        if (_download is not null)
        {
            throw new UiException("A download is already running.");
        }

        if (SpeechModels.Find(spec) is null)
        {
            throw new UiException("That speech model isn't one Nosedive can download.");
        }

        if (await _app.FreeBrainForSpeechSetupAsync() is { } busy)
        {
            return busy;
        }

        _download = new CancellationTokenSource();
        var progress = new Progress<SpeechSetup.Step>(step => _bridge.Emit("speechProgress", new { text = step.Text, fraction = step.Fraction }));
        var s = _app.Settings;
        try
        {
            var error = await SpeechSetup.InstallAsync(s.BrainExecutable, s.BrainWorkingDirectory, spec, progress, _download.Token);
            if (error is null)
            {
                _app.SpeechReady(spec);
            }

            return error;
        }
        catch (OperationCanceledException)
        {
            return "Download cancelled.";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return "Couldn't run the brain command: " + ex.Message;
        }
        finally
        {
            _download.Dispose();
            _download = null;
        }
    }

    /// <summary>Stops a running download (when quitting).</summary>
    public void CancelDownload() => _download?.Cancel();

    // ---------------------------------------------------------------- about

    private static string AboutText() => new StringBuilder()
        .AppendLine("================ LICENSE ================")
        .AppendLine(Resource("LICENSE"))
        .AppendLine("================ Open-source licenses ================")
        .AppendLine(Resource("THIRD_PARTY_NOTICES.md"))
        .ToString();

    public static string Resource(string name)
    {
        using var s = typeof(UiApi).Assembly.GetManifestResourceStream(name);
        return s is null ? $"({name} is missing from this build)" : new StreamReader(s).ReadToEnd();
    }

    // ---------------------------------------------------------------- modes

    public static string ModeName(SessionMode mode) => mode switch
    {
        SessionMode.DryRun => "dryRun",
        SessionMode.Background => "background",
        SessionMode.Drive => "drive",
        _ => "guide",
    };

    private static SessionMode ParseMode(string mode) => mode switch
    {
        "guide" => SessionMode.Guide,
        "background" => SessionMode.Background,
        "drive" => SessionMode.Drive,
        _ => SessionMode.DryRun,
    };
}
