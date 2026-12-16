using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Nosedive.Core.Audio;
using Nosedive.Core.Brain;
using Nosedive.Core.Geometry;
using Nosedive.Core.Logging;
using Nosedive.Core.Protocol;
using Nosedive.Core.Session;
using Nosedive.Windows.Audio;
using Nosedive.Windows.Automation;
using Nosedive.Windows.Capture;
using Nosedive.Windows.Input;
using Nosedive.Windows.Interop;
using Nosedive.Windows.Overlay;
using Nosedive.Windows.Safety;
using Nosedive.Windows.Security;
using Nosedive.Windows.Settings;
using Nosedive.Windows.Shell;
using Nosedive.Windows.Ui;
using Nosedive.Windows.Views;
using Forms = System.Windows.Forms;

namespace Nosedive.Windows;

/// <summary>
/// Owns the app: the tray icon, the main window (React in WebView2), the voice pill, the brain
/// process, the session and every Windows adapter. Session callbacks arrive on background threads
/// and are marshalled to the UI here. Every launch starts in dry run; a live mode is switched on
/// per run, always through a native confirmation.
/// </summary>
internal sealed class AppController : ISessionObserver, IDisposable
{
    private readonly Dispatcher _ui;
    private readonly TrafficLog _log = new();
    private readonly OverlayManager _overlay = new();
    private readonly VoicePill _pill = new();
    private readonly WindowsScreenSource _screen = new();
    private readonly SendInputSink _input = new();
    private readonly UiaAccessibility _uia = new();
    private readonly AppLauncher _launcher = new();
    private AppSettings _settings;
    private MainWindow? _main;
    private UiApi? _api;
    private Forms.NotifyIcon? _tray;
    private LowLevelHooks? _hooks;
    private PushToTalk? _ptt;
    private HandsFreeListener? _listener;
    private bool _listeningMuted;
    private Forms.ToolStripMenuItem? _muteItem;
    private BrainProcessHost? _brain;
    private string? _brainProvider;
    private SessionSupervisor? _supervisor;
    private CancellationTokenSource? _run;
    private SessionMode _mode = SessionMode.DryRun; // never restored from settings
    private bool _driveConsent;
    private string _status = "Not connected";
    private bool _connecting;
    private DateTime _voiceUntil = DateTime.MinValue; // a task starting before this came from speech
    private DateTime _levelSent = DateTime.MinValue;

    public AppController(Dispatcher ui)
    {
        _ui = ui;
        _settings = SettingsStore.Load() with { DryRun = true };
    }

    public bool Quitting { get; private set; }

    internal MainWindow? Main => _main;

    internal AppSettings Settings => _settings;

    internal TrafficLog Log => _log;

    public void Start()
    {
        _main = new MainWindow(this);
        _api = new UiApi(this, _main.Bridge);
        _api.Register();
        _tray = BuildTray();
        _overlay.Show();
        _pill.StopClicked += () => Stop("stopped from the voice pill");
        _screen.Notice += m => OnNotice(m);
        _log.Added += e => _main?.Bridge.Emit("activity", UiApi.ToUi(e));

        _hooks = new LowLevelHooks();
        _hooks.Observed += e => _supervisor?.Current?.OnUserInput(e);
        _hooks.Failed += m => OnNotice("The Esc-twice stop switch is not available (" + m + "). Live modes stay off.");

        CreatePushToTalk();

        if (Win32Windows.SelfIsElevated())
        {
            OnNotice("Nosedive is running as administrator. It doesn't need to; run it normally.");
        }

        RefreshStatus();
        _main.Show();
        if (Environment.GetEnvironmentVariable("NOSEDIVE_PILL_PREVIEW") == "1")
        {
            _ = PreviewPillAsync(); // for screenshots of the voice pill; it only animates, nothing listens
        }
    }

    private async Task PreviewPillAsync()
    {
        await Task.Delay(1500);
        _pill.Listening("Listening…");
        var rng = new Random(3);
        for (var i = 0; i < 40; i++)
        {
            _pill.SetLevel(0.35 + (rng.NextDouble() * 0.6));
            await Task.Delay(100);
        }

        _pill.Working("Transcribing");
        await Task.Delay(1200);
        _pill.Heard("Open Notepad and write a shopping list");
        await Task.Delay(2500);
        _pill.Working("Working");
        await Task.Delay(3000);
        _pill.Done();
    }

    // ---------------------------------------------------------------- commands from the UI

    public async Task ConnectAsync()
    {
        if (_supervisor is not null)
        {
            Feed(FeedKind.System, "Already connected. Stop first to change settings.");
            return;
        }

        if (!ProviderSpec.TryParse(_settings.Provider, out var spec, out var error) || spec is null)
        {
            Feed(FeedKind.Error, "Model: " + error);
            ShowSettings();
            return;
        }

        string? key = null;
        if (spec.NeedsApiKey && (key = CredentialStore.Read(spec.Vendor)) is null)
        {
            Feed(FeedKind.Error, $"{spec.Vendor} needs an API key. Add it in Models; it is kept in Windows Credential Manager.");
            ShowSettings();
            return;
        }

        if (_mode != SessionMode.DryRun && _hooks is null)
        {
            _mode = SessionMode.DryRun;
        }

        CaptureScope scope;
        try
        {
            scope = ResolveScope();
        }
        catch (InvalidOperationException e)
        {
            Feed(FeedKind.Error, e.Message);
            return;
        }

        _connecting = true;
        _status = "Connecting";
        RefreshStatus();
        _run = new CancellationTokenSource();
        var ct = _run.Token;
        string? ownerToken = null;
        try
        {
            if (_settings.ManageBrain)
            {
                ownerToken = await EnsureBrainAsync(spec, key, ct);
                if (ownerToken is null)
                {
                    _run.Dispose();
                    _run = null;
                    EndConnecting();
                    return;
                }
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Feed(FeedKind.Error, "Couldn't start the brain: " + e.Message);
            _run?.Dispose();
            _run = null;
            EndConnecting();
            return;
        }

        var options = new SessionOptions
        {
            Mode = _mode,
            DriveConsent = _mode == SessionMode.Drive && _driveConsent,
            Scope = scope,
            MaxFrameLongEdge = _settings.MaxFrameLongEdge,
            MaxFramesPerSecond = _settings.MaxFramesPerSecond,
            OwnerToken = ownerToken,
            ConfirmTimeout = TimeSpan.FromSeconds(_settings.ConfirmTimeoutSeconds),
            Voice = _settings.Voice,
        };
        var prompter = new DialogPrompter(_ui, m => _log.Add(TrafficDirection.Local, "confirm", m));
        var url = new Uri(string.Create(CultureInfo.InvariantCulture, $"ws://127.0.0.1:{_settings.BrainPort}/v1/session"));
        var live = _mode != SessionMode.DryRun;
        _supervisor = new SessionSupervisor(
            url,
            transport => new ClientSession(options, transport, _screen, this, _log, prompter, live ? _input : null, _uia, live ? _launcher : null),
            this);
        _overlay.ShowCaptureBorder(CaptureRegion(scope));
        Feed(FeedKind.Note, $"Connecting to {spec} in {Describe(_mode)} mode, seeing {scope.Describe()}.");
        var supervisor = _supervisor;
        _ = Task.Run(async () =>
        {
            try
            {
                await supervisor.RunAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _ = _ui.BeginInvoke(() =>
                {
                    if (ReferenceEquals(_supervisor, supervisor))
                    {
                        _supervisor = null;
                        _connecting = false;
                        StopListening();
                        _overlay.ShowCaptureBorder(null);
                        if (_status != "Stopped")
                        {
                            _status = "Not connected";
                        }

                        RefreshStatus();
                    }
                });
            }
        }, CancellationToken.None);
    }

    private void EndConnecting()
    {
        _connecting = false;
        _status = "Not connected";
        RefreshStatus();
    }

    public void SubmitText(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        if (_supervisor?.Current is not { Stopped: false } session)
        {
            Feed(FeedKind.System, "Not connected. Press Connect first.");
            return;
        }

        Feed(FeedKind.User, text);
        session.SubmitText(text);
    }

    /// <summary>
    /// The setup wizard's test: dry run, connect if needed, then one harmless task. Dry run never
    /// acts, so it only shows what it would do.
    /// </summary>
    public async Task RunDryRunTestAsync()
    {
        if (_mode != SessionMode.DryRun)
        {
            SetMode(SessionMode.DryRun);
        }

        if (_supervisor is null)
        {
            await ConnectAsync();
        }

        var until = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        while (_supervisor is not null && _supervisor.Current is not { Stopped: false } && DateTime.UtcNow < until)
        {
            await Task.Delay(200);
        }

        while (_supervisor is not null && _status is "Connecting" && DateTime.UtcNow < until)
        {
            await Task.Delay(200);
        }

        if (_supervisor?.Current is not { Stopped: false })
        {
            throw new UiException("Couldn't connect for the test. See Home for what went wrong.");
        }

        SubmitText("Open Notepad and type hello");
    }

    /// <summary>Stops the agent now: cancels actions, lets go of keys, disconnects, never reconnects.</summary>
    public void Stop(string reason)
    {
        var wasRunning = _supervisor is not null || _connecting;
        _supervisor?.Kill(reason);
        _run?.Cancel();
        _overlay.ClearAll();
        _overlay.ShowCaptureBorder(null);
        if (wasRunning && !Quitting)
        {
            _pill.Stopped();
        }
    }

    // ---------------------------------------------------------------- hands-free

    private bool HandsFreePossible =>
        _settings.HandsFree && _settings.Voice && BrainLaunchOptions.LocalSpeechModels.Contains(_settings.SpeechToText, StringComparer.Ordinal);

    private string WakeWord => string.IsNullOrWhiteSpace(_settings.WakeWord) ? "Nosedive" : _settings.WakeWord.Trim();

    private void StartListening()
    {
        if (_listener is { Running: true } || _listeningMuted)
        {
            return;
        }

        if (!HandsFreePossible)
        {
            if (_settings.HandsFree && _settings.Voice)
            {
                Feed(FeedKind.Note, "Hands-free listening needs a speech model on this PC (Voice), so room audio never leaves it. Push-to-talk still works.");
            }

            return;
        }

        _listener ??= CreateListener();
        _listener.Start();
        if (_listener.Running)
        {
            Feed(FeedKind.Note, $"Listening hands-free on this PC. Say \"{WakeWord}, …\" to ask; for a minute after, follow-ups need no name.");
        }

        RefreshStatus();
    }

    private void StopListening()
    {
        _listener?.Stop();
        RefreshStatus();
    }

    private HandsFreeListener CreateListener()
    {
        var listener = new HandsFreeListener();
        // The pill drops in with a live waveform as soon as speech starts, whether or not the
        // window is open. Speech that wasn't for it (no name) starts no task, and the pill
        // slides away again a few seconds after you stop.
        listener.SpeechStarted += pcm =>
        {
            _supervisor?.Current?.SubmitAudio(pcm);
            _ui.BeginInvoke(() => _pill.Listening("Listening…"));
            Level(pcm, pill: true);
        };
        listener.Chunk += pcm =>
        {
            _supervisor?.Current?.SubmitAudio(pcm);
            Level(pcm, pill: true);
        };
        listener.SpeechEnded += () =>
        {
            _supervisor?.Current?.EndAudio(WakeWord);
            _ui.BeginInvoke(() =>
            {
                _voiceUntil = DateTime.UtcNow + TimeSpan.FromSeconds(20);
                _main?.Bridge.Emit("level", 0);
                _pill.Working("Transcribing");
                _pill.Done(TimeSpan.FromSeconds(4)); // unless a task starts from it
            });
        };
        listener.Failed += m => OnNotice(m);
        return listener;
    }

    public void SetListeningMuted(bool muted)
    {
        _listeningMuted = muted;
        if (_muteItem is not null)
        {
            _muteItem.Checked = muted;
        }

        if (muted)
        {
            StopListening();
            Feed(FeedKind.Note, "Hands-free listening is muted. Push-to-talk still works.");
        }
        else if (_supervisor is not null)
        {
            StartListening();
        }

        _pill.Muted(muted, WakeWord);
        RefreshStatus();
    }

    /// <summary>Microphone level for the window's orb and, while talking, the pill's waveform.</summary>
    private void Level(byte[] pcm, bool pill)
    {
        var level = AudioLevel.Of(pcm);
        _ui.BeginInvoke(() =>
        {
            if (pill)
            {
                _pill.SetLevel(level);
            }

            var now = DateTime.UtcNow;
            if (now - _levelSent >= TimeSpan.FromMilliseconds(80))
            {
                _levelSent = now;
                _main?.Bridge.Emit("level", Math.Round(level, 3));
            }
        });
    }

    private void CreatePushToTalk()
    {
        _ptt?.Dispose();
        _ptt = new PushToTalk(_settings.PushToTalkModifiers, _settings.PushToTalkKey);
        _ptt.Started += () =>
        {
            _listener?.Pause(); // push-to-talk takes over the microphone
            _ui.BeginInvoke(() => _pill.Listening(_supervisor is null ? "Not connected: press Connect first" : "Listening…"));
        };
        _ptt.Chunk += pcm =>
        {
            _supervisor?.Current?.SubmitAudio(pcm);
            Level(pcm, pill: true);
        };
        _ptt.Ended += () =>
        {
            _supervisor?.Current?.EndAudio();
            _listener?.Resume();
            _ui.BeginInvoke(() =>
            {
                _main?.Bridge.Emit("level", 0);
                if (_supervisor is null)
                {
                    _pill.Done(TimeSpan.FromSeconds(1.5));
                    return;
                }

                _voiceUntil = DateTime.UtcNow + TimeSpan.FromSeconds(20);
                _pill.Working("Transcribing");
                _pill.Done(TimeSpan.FromSeconds(8)); // unless a task starts from it
            });
        };
        _ptt.Failed += m => OnNotice("Microphone: " + m);
        if (!_ptt.Registered)
        {
            OnNotice($"Push-to-talk ({HotkeyNames.Describe(_settings.PushToTalkModifiers, _settings.PushToTalkKey)}) is taken by another app. Pick other keys in Voice, or type instead.");
        }
    }

    /// <summary>Saves the assistant's name now (it answers to it from the next thing said).</summary>
    public void Rename(string name)
    {
        _settings = _settings with { WakeWord = name, HandsFree = true, NameChosen = true };
        SettingsStore.Save(_settings);
        _main?.PushSettings(_settings);
        RefreshStatus();
    }

    /// <summary>For Settings: whether push-to-talk could use these keys (ours count as free).</summary>
    public bool HotkeyAvailable(uint modifiers, uint key) =>
        (_ptt is { Registered: true } p && p.Modifiers == modifiers && p.Key == key) || PushToTalk.IsFree(modifiers, key);

    /// <summary>Stops an idle brain so the speech engine can be installed into its environment, or says why not.</summary>
    public async Task<string?> FreeBrainForSpeechSetupAsync()
    {
        if (_supervisor is not null)
        {
            return "Press Stop on Home first; the brain is in use.";
        }

        if (_brain is not null)
        {
            await _brain.StopAsync();
            _brain = null;
            _brainProvider = null;
        }

        return null;
    }

    /// <summary>
    /// A speech model finished downloading: turn voice on with it, make sure push-to-talk has keys
    /// that work (the first free preset if the saved ones are taken), save, and say so.
    /// </summary>
    public AppSettings SpeechReady(string spec)
    {
        var updated = _settings with { SpeechToText = spec, Voice = true };
        if (_ptt is not { Registered: true })
        {
            foreach (var (m, k) in HotkeyNames.Presets)
            {
                if (PushToTalk.IsFree(m, k))
                {
                    updated = updated with { PushToTalkModifiers = m, PushToTalkKey = k };
                    break;
                }
            }
        }

        var keysChanged = updated.PushToTalkModifiers != _settings.PushToTalkModifiers || updated.PushToTalkKey != _settings.PushToTalkKey;
        _settings = updated;
        SettingsStore.Save(updated);
        if (keysChanged || _ptt is not { Registered: true })
        {
            CreatePushToTalk();
        }

        Feed(FeedKind.Note, _ptt is { Registered: true }
            ? $"Voice is ready ({spec}): hold {HotkeyNames.Describe(updated.PushToTalkModifiers, updated.PushToTalkKey)} and speak. Press Connect to start."
            : $"Voice is ready ({spec}), but every push-to-talk shortcut is taken. Record another one in Voice.");
        _main?.PushSettings(updated);
        RefreshStatus();
        return updated;
    }

    public void ShowSettings() => _main?.Navigate("models");

    public void ShowActivity() => _main?.Navigate("activity");

    public void ShowAbout() => _main?.Navigate("about");

    /// <summary>Settings checked by the interface: save them and apply what changed now.</summary>
    public void ApplySettings(AppSettings result)
    {
        result = result with { DryRun = true }; // every launch and every run starts in dry run anyway
        var keysChanged = result.PushToTalkModifiers != _settings.PushToTalkModifiers || result.PushToTalkKey != _settings.PushToTalkKey;
        var renamed = result.WakeWord != _settings.WakeWord;
        var listeningChanged = result.HandsFree != _settings.HandsFree;
        _settings = result;
        SettingsStore.Save(result);
        if (renamed && result.HandsFree)
        {
            // Takes effect with the next thing you say; the old name no longer works.
            Feed(FeedKind.Note, $"It now answers to \"{WakeWord}\".");
        }

        if (listeningChanged && _supervisor is not null)
        {
            if (result.HandsFree)
            {
                StartListening();
            }
            else
            {
                StopListening();
                Feed(FeedKind.Note, "Hands-free listening is off. Push-to-talk still works.");
            }
        }

        if (keysChanged)
        {
            CreatePushToTalk();
            if (_ptt?.Registered == true)
            {
                Feed(FeedKind.Note, $"Push-to-talk is now {HotkeyNames.Describe(result.PushToTalkModifiers, result.PushToTalkKey)}: hold it and speak.");
            }
        }

        _main?.PushSettings(_settings);
        RefreshStatus();
    }

    public void Quit()
    {
        Quitting = true;
        _api?.CancelDownload();
        Stop("quitting");
        _main?.Close();
        _ = ShutdownAsync();
    }

    private async Task ShutdownAsync()
    {
        if (_brain is not null)
        {
            await _brain.StopAsync();
        }

        Application.Current.Shutdown();
    }

    // ---------------------------------------------------------------- modes

    /// <summary>Switch mode for this run. Leaving dry run always asks natively first. Returns the mode now in effect.</summary>
    public SessionMode SetMode(SessionMode mode)
    {
        if (mode == _mode)
        {
            return _mode;
        }

        if (mode != SessionMode.DryRun)
        {
            if (_hooks is null)
            {
                ChoiceDialog.Tell(_main, "Live modes are off", "The Esc-twice stop switch isn't working, so Nosedive stays in dry run.");
                return _mode;
            }

            var what = mode switch
            {
                SessionMode.Background => "act inside the one app you picked (Settings → What Nosedive can see → one app's window), through its accessibility controls",
                SessionMode.Drive => "move your mouse and type on your desktop",
                _ => "point at things on your screen without clicking or typing",
            };
            var yes = ChoiceDialog.Ask(
                _main,
                "Leave dry run?",
                $"In {Describe(mode)} mode Nosedive will {what}.\n\nSend, delete, buy and pay always ask you first. Press Esc twice at any time to stop everything.",
                $"Switch to {Describe(mode)}");
            if (!yes)
            {
                return _mode;
            }
        }

        var wasConnected = _supervisor is not null;
        Stop("mode changed");
        _mode = mode;
        _driveConsent = mode == SessionMode.Drive;
        RefreshStatus();
        Feed(FeedKind.Note, $"Mode: {Describe(mode)}." + (wasConnected ? " Press Connect to start again." : ""));
        return _mode;
    }

    private static string Describe(SessionMode mode) => mode switch
    {
        SessionMode.DryRun => "dry run",
        SessionMode.Background => "background",
        SessionMode.Drive => "drive",
        _ => "guide",
    };

    // ---------------------------------------------------------------- brain and scope

    private async Task<string?> EnsureBrainAsync(ProviderSpec spec, string? key, CancellationToken ct)
    {
        if (_brain is { IsRunning: true } && _brainProvider == spec + " " + _settings.SpeechToText)
        {
            return _brain.OwnerToken;
        }

        if (_brain is not null)
        {
            await _brain.StopAsync();
            _brain = null;
        }

        if (await BrainProcessHost.IsListeningAsync(_settings.BrainPort, ct))
        {
            Feed(FeedKind.Error, $"Something is already listening on port {_settings.BrainPort}. Stop it, change the port in Models, or turn off \"Start the brain for me\" to use it.");
            return null;
        }

        var options = new BrainLaunchOptions
        {
            Executable = _settings.BrainExecutable,
            WorkingDirectory = _settings.BrainWorkingDirectory,
            Port = _settings.BrainPort,
            Provider = spec,
            SpeechToText = string.IsNullOrWhiteSpace(_settings.SpeechToText) ? null : _settings.SpeechToText,
        };
        string? speechKey = null;
        if (options.SpeechVendor is { } speechVendor)
        {
            speechKey = speechVendor == spec.Vendor ? key : CredentialStore.Read(speechVendor);
            if (speechKey is null)
            {
                Feed(FeedKind.Note, $"Voice uses {options.SpeechToText}, which needs a {speechVendor} key. Add one in Models, or pick a speech model on this PC in Voice. Typing still works.");
            }
        }
        else if (options.UsesLocalSpeech)
        {
            Feed(FeedKind.Note, $"Voice uses {options.SpeechToText} on this PC. The first time, the brain may need to download the speech engine; if voice fails, see Activity.");
        }

        var brain = new BrainProcessHost(options, key, speechKey);
        brain.OutputReceived += line => _log.Add(TrafficDirection.Local, "brain", line);
        brain.Exited += code => OnNotice($"The brain exited (code {code}). See Activity for its output.");
        Feed(FeedKind.Note, $"Starting the brain ({spec})…");
        brain.Start();
        _brain = brain;
        _brainProvider = spec + " " + _settings.SpeechToText;
        if (!await brain.WaitUntilListeningAsync(TimeSpan.FromSeconds(90), ct))
        {
            Feed(FeedKind.Error, "The brain didn't start listening. Check Models → Brain and Activity.");
            await brain.StopAsync();
            _brain = null;
            return null;
        }

        return brain.OwnerToken;
    }

    private CaptureScope ResolveScope()
    {
        switch (_settings.CaptureScope)
        {
            case CaptureScopeKind.AllMonitors:
                return new AllMonitorsScope();
            case CaptureScopeKind.Monitor:
                return new MonitorScope(_settings.MonitorId);
            case CaptureScopeKind.AppWindow:
                var name = _settings.AppProcessName ?? "";
                var app = Win32Windows.FindApp(name)
                    ?? throw new InvalidOperationException($"No open window for \"{name}\". Open the app first, or change Settings → What Nosedive can see.");
                if (Win32Windows.IsElevated(app.ProcessId))
                {
                    throw new InvalidOperationException($"{app.Name} is running as administrator. Windows doesn't let a normal app see or control it, so Nosedive can't. Run {app.Name} normally, or pick another app.");
                }

                return new WindowScope(app);
            default:
                return new MonitorScope(1);
        }
    }

    private PhysicalRect? CaptureRegion(CaptureScope scope)
    {
        var layout = _screen.GetLayout();
        return scope switch
        {
            MonitorScope m => layout.Displays.FirstOrDefault(d => d.Id == m.DisplayId)?.Bounds,
            AllMonitorsScope => layout.VirtualScreen,
            WindowScope w => Win32Windows.Bounds(new global::Windows.Win32.Foundation.HWND(w.App.WindowHandle)),
            _ => null,
        };
    }

    // ---------------------------------------------------------------- tray

    private Forms.NotifyIcon BuildTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Show Nosedive", null, (_, _) => ShowMain());
        menu.Items.Add("Connect", null, (_, _) => _ = ConnectAsync());
        menu.Items.Add("Stop (Esc twice)", null, (_, _) => Stop("stopped from the tray"));
        var modes = new Forms.ToolStripMenuItem("Mode");
        foreach (var m in new[] { SessionMode.DryRun, SessionMode.Guide, SessionMode.Background, SessionMode.Drive })
        {
            var item = new Forms.ToolStripMenuItem(Describe(m)) { Tag = m };
            item.Click += (_, _) => SetMode(m);
            modes.DropDownItems.Add(item);
        }

        modes.DropDownOpening += (_, _) =>
        {
            foreach (Forms.ToolStripMenuItem i in modes.DropDownItems)
            {
                i.Checked = (SessionMode)i.Tag! == _mode;
            }
        };
        menu.Items.Add(modes);
        _muteItem = new Forms.ToolStripMenuItem("Mute listening") { CheckOnClick = true };
        _muteItem.Click += (_, _) => SetListeningMuted(_muteItem.Checked);
        menu.Items.Add(_muteItem);
        menu.Items.Add("Settings", null, (_, _) => _main?.Navigate("voice"));
        menu.Items.Add("Activity", null, (_, _) => ShowActivity());
        menu.Items.Add("About and open-source licenses", null, (_, _) => ShowAbout());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Quit());

        using var iconStream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/nosedive.ico")).Stream;
        menu.Renderer = new TrayRenderer();
        var tray = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(iconStream),
            Text = "Nosedive",
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.DoubleClick += (_, _) => ShowMain();
        return tray;
    }

    private void ShowMain() => _main?.Navigate("home");

    private void RefreshStatus()
    {
        var sees = _settings.CaptureScope switch
        {
            CaptureScopeKind.AllMonitors => "All monitors",
            CaptureScopeKind.Monitor => $"Monitor {_settings.MonitorId}",
            CaptureScopeKind.AppWindow => $"The {_settings.AppProcessName} window only",
            _ => "Primary monitor",
        };
        var connected = _supervisor?.Current is { Stopped: false } && !_connecting;
        _main?.SetStatus(new UiStatus
        {
            Connected = connected,
            Connecting = _connecting,
            Label = _status,
            Mode = UiApi.ModeName(_mode),
            Provider = _settings.Provider,
            Sees = sees,
            Name = WakeWord,
            Listening = _listener is { Running: true },
            Muted = _listeningMuted,
            PushToTalk = HotkeyNames.Describe(_settings.PushToTalkModifiers, _settings.PushToTalkKey),
            StopSwitch = _hooks is not null,
        });
        _pill.SetDryRun(_mode == SessionMode.DryRun);
        if (_tray is not null)
        {
            var text = $"Nosedive · {_status}";
            _tray.Text = text.Length > 63 ? text[..63] : text;
        }
    }

    private void Feed(FeedKind kind, string text, bool? dryRun = null) => _main?.Add(kind, text, dryRun);

    // ---------------------------------------------------------------- ISessionObserver (any thread)

    public void OnConnected(SessionCreated created) => Ui(() =>
    {
        _connecting = false;
        _status = "Connected";
        Feed(FeedKind.Note, $"Connected to the brain: {created.Provider ?? "unknown model"}.");
        StartListening();
        RefreshStatus();
    });

    public void OnLabel(string label, string? detail) => Ui(() =>
    {
        if (_supervisor is null)
        {
            return; // a late label after Stop must not bring "Listening" back
        }

        _connecting = false;
        _status = label;
        if (label is "Listening" or "Paused")
        {
            _pill.Done();
        }
        else
        {
            _pill.Working(label);
        }

        RefreshStatus();
    });

    public void OnSay(string text) => Ui(() =>
    {
        Feed(FeedKind.Assistant, text);
        _pill.Say(text);
    });

    public void OnTask(TaskUpdated task) => Ui(() =>
    {
        switch (task.State)
        {
            case TaskState.Active:
                Feed(FeedKind.Task, task.Title);
                if (DateTime.UtcNow < _voiceUntil)
                {
                    _voiceUntil = DateTime.MinValue;
                    _pill.Heard(task.Title);
                }

                break;
            case TaskState.Queued:
                Feed(FeedKind.Note, "Queued: " + task.Title);
                break;
            case TaskState.Done:
                Feed(FeedKind.Note, "Done: " + task.Title);
                _pill.Done();
                break;
            default:
                Feed(FeedKind.Note, "Stopped: " + task.Title);
                _pill.Done();
                break;
        }
    });

    public void OnError(string code, string message) => Ui(() =>
    {
        Feed(FeedKind.Error, message.Length > 0 ? message : code);
        if (DateTime.UtcNow < _voiceUntil && code is "audio" or "audio_empty" or "audio_busy" or "missing_key")
        {
            _voiceUntil = DateTime.MinValue;
            _pill.Notice(message);
        }
    });

    public void OnAction(ActionPreview preview) => Ui(() =>
    {
        _overlay.ShowAction(preview);
        Feed(FeedKind.Action, preview.Line, preview.DryRun);
    });

    public void OnTarget(PhysicalPoint point) => Ui(() => _overlay.ShowTarget(point));

    public void OnInk(InkDraw ink, FrameMapping? mapping) => Ui(() => _overlay.Ink(ink, mapping));

    public void OnStopped(string reason) => Ui(() =>
    {
        StopListening();
        _overlay.ClearAll();
        _connecting = false;
        _status = "Stopped";
        _pill.Stopped();
        Feed(FeedKind.System, "Stopped: " + reason + ". Press Connect to start again.");
        RefreshStatus();
    });

    public void OnNotice(string message) => Ui(() => Feed(FeedKind.Note, message));

    private void Ui(Action action) => _ui.BeginInvoke(action);

    public void Dispose()
    {
        Stop("closing");
        _run?.Dispose();
        _hooks?.Dispose();
        _ptt?.Dispose();
        _listener?.Dispose();
        _screen.Dispose();
        _uia.Dispose();
        _overlay.Dispose();
        _pill.Close();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }

        _brain?.StopAsync().GetAwaiter().GetResult();
    }
}
