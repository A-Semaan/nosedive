using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Threading;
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
using Nosedive.Windows.Views;
using Forms = System.Windows.Forms;

namespace Nosedive.Windows;

/// <summary>
/// Owns the app: the tray icon, the panel, the brain process, the session and every Windows
/// adapter. Session callbacks arrive on background threads and are marshalled to the UI here.
/// Every launch starts in dry-run; a live mode is switched on per run from the tray menu.
/// </summary>
internal sealed class AppController : ISessionObserver, IDisposable
{
    private readonly Dispatcher _ui;
    private readonly TrafficLog _log = new();
    private readonly OverlayManager _overlay = new();
    private readonly WindowsScreenSource _screen = new();
    private readonly SendInputSink _input = new();
    private readonly UiaAccessibility _uia = new();
    private readonly AppLauncher _launcher = new();
    private AppSettings _settings;
    private MainWindow? _main;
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
    private TextWindow? _activity;
    private SessionMode _mode = SessionMode.DryRun; // never restored from settings
    private bool _driveConsent;
    private string _status = "Not connected";

    public AppController(Dispatcher ui)
    {
        _ui = ui;
        _settings = SettingsStore.Load() with { DryRun = true };
    }

    public bool Quitting { get; private set; }

    public void Start()
    {
        _main = new MainWindow(this);
        _tray = BuildTray();
        _overlay.Show();
        _screen.Notice += m => OnNotice(m);
        _log.Added += e => _ui.BeginInvoke(() => _activity?.Append(Format(e)));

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
        _main.Add("Nosedive starts in dry run: it shows what it would do and never acts. Press Connect to begin.");
        _ui.BeginInvoke(AskForNameOnce, DispatcherPriority.ApplicationIdle);
    }

    // ---------------------------------------------------------------- commands from the UI

    public async Task ConnectAsync()
    {
        if (_supervisor is not null)
        {
            _main?.Add("Already connected. Stop first to change settings.");
            return;
        }

        if (!ProviderSpec.TryParse(_settings.Provider, out var spec, out var error) || spec is null)
        {
            _main?.Add("Model: " + error);
            ShowSettings();
            return;
        }

        string? key = null;
        if (spec.NeedsApiKey && (key = CredentialStore.Read(spec.Vendor)) is null)
        {
            _main?.Add($"{spec.Vendor} needs an API key. Add it in Settings; it is kept in Windows Credential Manager.");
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
            _main?.Add(e.Message);
            return;
        }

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
                    return;
                }
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _main?.Add("Couldn't start the brain: " + e.Message);
            _run?.Dispose();
            _run = null;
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
        _main?.Add($"Connecting to {spec} in {Describe(_mode)} mode, seeing {scope.Describe()}.");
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
                        StopListening();
                        _overlay.ShowCaptureBorder(null);
                        _status = "Not connected";
                        RefreshStatus();
                    }
                });
            }
        }, CancellationToken.None);
    }

    public void SubmitText(string text)
    {
        if (_supervisor?.Current is not { Stopped: false } session)
        {
            _main?.Add("Not connected. Press Connect first.");
            return;
        }

        _main?.Add("You: " + text);
        session.SubmitText(text);
    }

    /// <summary>Stops the agent now: cancels actions, lets go of keys, disconnects, never reconnects.</summary>
    public void Stop(string reason)
    {
        _supervisor?.Kill(reason);
        _run?.Cancel();
        _overlay.ClearAll();
        _overlay.ShowCaptureBorder(null);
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
                _main?.Add("Hands-free listening needs a speech model on this PC (Settings → Voice), so room audio never leaves it. Push-to-talk still works.");
            }

            return;
        }

        _listener ??= CreateListener();
        _listener.Start();
        if (_listener.Running)
        {
            _overlay.SetStatus($"Listening for \"{WakeWord}\"");
            _main?.Add($"Listening hands-free on this PC. Say \"{WakeWord}, …\" to ask; for a minute after, follow-ups need no name. Mute it from the tray.");
        }
    }

    private void StopListening()
    {
        _listener?.Stop();
    }

    private HandsFreeListener CreateListener()
    {
        var listener = new HandsFreeListener();
        listener.SpeechStarted += pcm =>
        {
            _supervisor?.Current?.SubmitAudio(pcm);
            _ui.BeginInvoke(() => _overlay.SetStatus("Hearing you…"));
        };
        listener.Chunk += pcm => _supervisor?.Current?.SubmitAudio(pcm);
        listener.SpeechEnded += () =>
        {
            _supervisor?.Current?.EndAudio(WakeWord);
            _ui.BeginInvoke(() =>
            {
                // Stop also ends any speech in progress; don't claim to listen after that.
                if (_listener is { Running: true })
                {
                    _overlay.SetStatus($"Listening for \"{WakeWord}\"");
                }
            });
        };
        listener.Failed += m => OnNotice(m);
        return listener;
    }

    private void SetListeningMuted(bool muted)
    {
        _listeningMuted = muted;
        if (_muteItem is not null)
        {
            _muteItem.Checked = muted;
        }

        if (muted)
        {
            StopListening();
            _overlay.SetStatus("Listening muted");
            _main?.Add("Hands-free listening is muted. Push-to-talk still works.");
        }
        else if (_supervisor is not null)
        {
            StartListening();
        }
    }

    private void CreatePushToTalk()
    {
        _ptt?.Dispose();
        _ptt = new PushToTalk(_settings.PushToTalkModifiers, _settings.PushToTalkKey);
        _ptt.Started += () =>
        {
            _listener?.Pause(); // push-to-talk takes over the microphone
            _ui.BeginInvoke(() => _overlay.SetStatus("Listening…"));
        };
        _ptt.Chunk += pcm => _supervisor?.Current?.SubmitAudio(pcm);
        _ptt.Ended += () =>
        {
            _supervisor?.Current?.EndAudio();
            _listener?.Resume();
        };
        _ptt.Failed += m => OnNotice("Microphone: " + m);
        if (!_ptt.Registered)
        {
            OnNotice($"Push-to-talk ({HotkeyNames.Describe(_settings.PushToTalkModifiers, _settings.PushToTalkKey)}) is taken by another app. Pick other keys in Settings → Voice, or type instead.");
        }
    }

    /// <summary>Saves the assistant's name now (it answers to it from the next thing said).</summary>
    public void Rename(string name)
    {
        _settings = _settings with { WakeWord = name, HandsFree = true, NameChosen = true };
        SettingsStore.Save(_settings);
        _main?.Add($"It answers to \"{WakeWord}\" now.");
        if (_listener is { Running: true })
        {
            _overlay.SetStatus($"Listening for \"{WakeWord}\"");
        }
    }

    /// <summary>Asks once what to call the assistant (existing installs, and anyone who skipped it).</summary>
    private void AskForNameOnce()
    {
        if (_settings.NameChosen || !_settings.HandsFree)
        {
            return;
        }

        // Shown without taking focus, so keys typed elsewhere at startup can't answer it.
        var dialog = new NameDialog(WakeWord, beforeSignIn: false) { Owner = _main, ShowActivated = false };
        if (dialog.ShowDialog() == true)
        {
            Rename(dialog.ChosenName);
        }
        else
        {
            _settings = _settings with { NameChosen = true };
            SettingsStore.Save(_settings);
        }
    }

    /// <summary>For Settings: whether push-to-talk could use these keys (ours count as free).</summary>
    public bool HotkeyAvailable(uint modifiers, uint key) =>
        (_ptt is { Registered: true } p && p.Modifiers == modifiers && p.Key == key) || PushToTalk.IsFree(modifiers, key);

    /// <summary>Stops an idle brain so the speech engine can be installed into its environment, or says why not.</summary>
    public async Task<string?> FreeBrainForSpeechSetupAsync()
    {
        if (_supervisor is not null)
        {
            return "Press Stop in the main window first; the brain is in use.";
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

        _main?.Add(_ptt is { Registered: true }
            ? $"Voice is ready ({spec}): hold {HotkeyNames.Describe(updated.PushToTalkModifiers, updated.PushToTalkKey)} and speak. Press Connect to start."
            : $"Voice is ready ({spec}), but every push-to-talk shortcut is taken. Record another one in Settings → Voice.");
        return updated;
    }

    public void ShowSettings()
    {
        var window = new SettingsWindow(_settings, this) { Owner = _main?.IsVisible == true ? _main : null };
        if (window.ShowDialog() == true && window.Result is { } result)
        {
            var keysChanged = result.PushToTalkModifiers != _settings.PushToTalkModifiers || result.PushToTalkKey != _settings.PushToTalkKey;
            var renamed = result.WakeWord != _settings.WakeWord;
            var listeningChanged = result.HandsFree != _settings.HandsFree;
            _settings = result;
            SettingsStore.Save(result);
            if (renamed && result.HandsFree)
            {
                // Takes effect with the next thing you say; the old name no longer works.
                _main?.Add($"It now answers to \"{WakeWord}\".");
                if (_listener is { Running: true })
                {
                    _overlay.SetStatus($"Listening for \"{WakeWord}\"");
                }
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
                    _main?.Add("Hands-free listening is off. Push-to-talk still works.");
                }
            }

            if (keysChanged)
            {
                CreatePushToTalk();
                if (_ptt?.Registered == true)
                {
                    _main?.Add($"Push-to-talk is now {HotkeyNames.Describe(result.PushToTalkModifiers, result.PushToTalkKey)}: hold it and speak.");
                }
            }
            if (!result.DryRun && _mode == SessionMode.DryRun)
            {
                _main?.Add("Dry run stays on until you pick a live mode from the tray menu for this run.");
            }

            RefreshStatus();
        }
    }

    public void ShowActivity()
    {
        if (_activity is { IsLoaded: true })
        {
            _activity.Activate();
            return;
        }

        var text = new StringBuilder()
            .AppendLine("Everything Nosedive sent to the brain, and which model the brain forwards it to.")
            .AppendLine("Keys are never logged. Frames and audio are listed by size, not content.")
            .AppendLine();
        foreach (var e in _log.Snapshot())
        {
            text.AppendLine(Format(e));
        }

        _activity = new TextWindow("Nosedive activity log", text.ToString());
        _activity.Closed += (_, _) => _activity = null;
        _activity.Show();
    }

    public void ShowAbout()
    {
        var version = typeof(AppController).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
        var text = new StringBuilder()
            .AppendLine(CultureInfo.InvariantCulture, $"Nosedive for Windows {version}")
            .AppendLine()
            .AppendLine("Nosedive is a fork of Freefall (https://github.com/walidboulanouar/freefall) by walidboulanouar,")
            .AppendLine("used under the MIT License. Not affiliated with Freefall or OpenAI.")
            .AppendLine()
            .AppendLine("================ LICENSE ================")
            .AppendLine(TextWindow.Resource("LICENSE"))
            .AppendLine("================ Open-source licenses ================")
            .AppendLine(TextWindow.Resource("THIRD_PARTY_NOTICES.md"));
        new TextWindow("About Nosedive · Open-source licenses", text.ToString()) { Owner = _main?.IsVisible == true ? _main : null }.Show();
    }

    public void Quit()
    {
        Quitting = true;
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

    private void SetMode(SessionMode mode)
    {
        if (mode == _mode)
        {
            return;
        }

        if (mode != SessionMode.DryRun)
        {
            if (_hooks is null)
            {
                MessageBox.Show("The Esc-twice stop switch isn't working, so live modes are off.", "Nosedive");
                return;
            }

            var what = mode switch
            {
                SessionMode.Background => "act inside the one app you picked (Settings → What Nosedive can see → one app's window), through its accessibility controls",
                SessionMode.Drive => "move your mouse and type on your desktop",
                _ => "point at things on your screen without clicking or typing",
            };
            var answer = MessageBox.Show(
                $"In {Describe(mode)} mode Nosedive will {what}.\n\nSend, delete, buy and pay always ask you first. Press Esc twice at any time to stop everything.\n\nSwitch to {Describe(mode)} for this run?",
                "Nosedive: leave dry run?",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
        }

        var wasConnected = _supervisor is not null;
        Stop("mode changed");
        _mode = mode;
        _driveConsent = mode == SessionMode.Drive;
        RefreshStatus();
        _main?.Add($"Mode: {Describe(mode)}." + (wasConnected ? " Press Connect to start again." : ""));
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
            _main?.Add($"Something is already listening on port {_settings.BrainPort}. Stop it, change the port, or turn off \"Start the brain for me\" to use it.");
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
                _main?.Add($"Voice uses {options.SpeechToText}, which needs a {speechVendor} key. Add one in Settings, or pick a speech model on this PC. Typing still works.");
            }
        }
        else if (options.UsesLocalSpeech)
        {
            _main?.Add($"Voice uses {options.SpeechToText} on this PC. The first time, the brain may need to download the speech engine; if voice fails, see the activity log.");
        }

        var brain = new BrainProcessHost(options, key, speechKey);
        brain.OutputReceived += line => _log.Add(TrafficDirection.Local, "brain", line);
        brain.Exited += code => OnNotice($"The brain exited (code {code}). See the activity log for its output.");
        _main?.Add($"Starting the brain ({spec})…");
        brain.Start();
        _brain = brain;
        _brainProvider = spec + " " + _settings.SpeechToText;
        if (!await brain.WaitUntilListeningAsync(TimeSpan.FromSeconds(90), ct))
        {
            _main?.Add("The brain didn't start listening. Check Settings → Brain and the activity log.");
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
        menu.Items.Add("Settings…", null, (_, _) => ShowSettings());
        menu.Items.Add("Activity log", null, (_, _) => ShowActivity());
        menu.Items.Add("About and open-source licenses", null, (_, _) => ShowAbout());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Quit());

        using var iconStream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/nosedive.ico")).Stream;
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

    private void ShowMain()
    {
        if (_main is null)
        {
            return;
        }

        _main.Show();
        _main.Activate();
    }

    private void RefreshStatus()
    {
        var scope = _settings.CaptureScope switch
        {
            CaptureScopeKind.AllMonitors => "Sees: all monitors",
            CaptureScopeKind.Monitor => $"Sees: monitor {_settings.MonitorId}",
            CaptureScopeKind.AppWindow => $"Sees: the {_settings.AppProcessName} window only",
            _ => "Sees: primary monitor",
        };
        _main?.SetStatus(_status, "Model: " + _settings.Provider, scope + " · mode: " + Describe(_mode), _mode == SessionMode.DryRun);
        if (_tray is not null)
        {
            var text = $"Nosedive · {_status}";
            _tray.Text = text.Length > 63 ? text[..63] : text;
        }
    }

    private static string Format(TrafficEntry e)
    {
        var arrow = e.Direction switch
        {
            TrafficDirection.ToBrain => "→",
            TrafficDirection.FromBrain => "←",
            _ => "·",
        };
        var size = e.Bytes > 0 ? string.Create(CultureInfo.InvariantCulture, $" ({e.Bytes:N0} bytes)") : "";
        var to = e.Direction == TrafficDirection.ToBrain ? " to " + e.Destination : "";
        return string.Create(CultureInfo.InvariantCulture, $"{e.Time.ToLocalTime():HH:mm:ss} {arrow} {e.Kind}{to}: {e.Summary}{size}");
    }

    // ---------------------------------------------------------------- ISessionObserver (any thread)

    public void OnConnected(SessionCreated created) => Ui(() =>
    {
        _status = "Connected";
        _main?.Add($"Connected to the brain: {created.Provider ?? "unknown model"}.");
        StartListening();
        RefreshStatus();
    });

    public void OnLabel(string label, string? detail) => Ui(() =>
    {
        _status = label;
        _overlay.SetStatus(label);
        RefreshStatus();
    });

    public void OnSay(string text) => Ui(() => _main?.Add(WakeWord + ": " + text));

    public void OnTask(TaskUpdated task) => Ui(() => _main?.Add($"Task {task.State.ToString().ToLowerInvariant()}: {task.Title}"));

    public void OnError(string code, string message) => Ui(() => _main?.Add($"Error ({code}): {message}"));

    public void OnAction(ActionPreview preview) => Ui(() =>
    {
        _overlay.ShowAction(preview);
        _main?.Add((preview.DryRun ? "Would do: " : "Doing: ") + preview.Line);
    });

    public void OnTarget(PhysicalPoint point) => Ui(() => _overlay.ShowTarget(point));

    public void OnInk(InkDraw ink, FrameMapping? mapping) => Ui(() => _overlay.Ink(ink, mapping));

    public void OnStopped(string reason) => Ui(() =>
    {
        StopListening();
        _overlay.ClearAll();
        _overlay.SetStatus("Stopped");
        _status = "Stopped";
        _main?.Add("Stopped: " + reason + ". Press Connect to start again.");
        RefreshStatus();
    });

    public void OnNotice(string message) => Ui(() => _main?.Add("Note: " + message));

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
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }

        _brain?.StopAsync().GetAwaiter().GetResult();
    }
}
