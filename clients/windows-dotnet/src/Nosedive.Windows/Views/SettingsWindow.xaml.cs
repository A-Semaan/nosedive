using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Nosedive.Core.Brain;
using Nosedive.Windows.Security;
using Nosedive.Windows.Settings;
using Nosedive.Windows.Shell;

namespace Nosedive.Windows.Views;

public partial class SettingsWindow : Window
{
    private readonly AppController? _app;
    private AppSettings _original;
    private CancellationTokenSource? _download;

    internal SettingsWindow(AppSettings settings, AppController? app = null)
    {
        _original = settings;
        _app = app;
        InitializeComponent();
        ProviderBox.Text = settings.Provider;
        ManageBrainBox.IsChecked = settings.ManageBrain;
        BrainExeBox.Text = settings.BrainExecutable;
        BrainDirBox.Text = settings.BrainWorkingDirectory ?? "";
        PortBox.Text = settings.BrainPort.ToString(CultureInfo.InvariantCulture);
        ScopeBox.SelectedIndex = (int)settings.CaptureScope;
        ScopeArgBox.Text = settings.CaptureScope == CaptureScopeKind.AppWindow ? settings.AppProcessName ?? "" : settings.MonitorId.ToString(CultureInfo.InvariantCulture);
        FpsBox.Text = settings.MaxFramesPerSecond.ToString(CultureInfo.InvariantCulture);
        DryRunBox.IsChecked = settings.DryRun;
        ConfirmBox.Text = settings.ConfirmTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        FillHotkeys(settings.PushToTalkModifiers, settings.PushToTalkKey);
        HotkeyBox.SelectionChanged += (_, _) => ShowHotkeyState();
        SpeechBox.Text = settings.SpeechToText;
        HandsFreeBox.IsChecked = settings.HandsFree;
        WakeWordBox.Text = settings.WakeWord;
        SpeechBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(async (_, _) => await RefreshSpeechAsync()));
        Loaded += async (_, _) => await RefreshSpeechAsync();
        Closing += (_, e) =>
        {
            if (_download is null)
            {
                return;
            }

            var answer = MessageBox.Show(this, "A voice model is still downloading. Closing Settings stops it, and it starts again from zero next time. Stop the download?", "Nosedive", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer == MessageBoxResult.Yes)
            {
                _download?.Cancel();
            }
            else
            {
                e.Cancel = true;
            }
        };
        ProviderBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => ShowKeyState()));
        ShowKeyState();
        Loaded += async (_, _) => await RefreshChatGptAsync();
        ShowAccountState();
        Activated += async (_, _) => await RefreshChatGptAsync();
    }

    public AppSettings? Result { get; private set; }

    private void ShowKeyState()
    {
        if (!ProviderSpec.TryParse(ProviderBox.Text, out var spec, out _) || spec is null)
        {
            KeyState.Text = "";
            return;
        }

        KeyState.Text = !spec.NeedsApiKey
            ? "This model needs no key."
            : CredentialStore.Exists(spec.Vendor)
                ? $"A {spec.Vendor} key is stored in Windows Credential Manager. Type a new one to replace it."
                : $"No {spec.Vendor} key stored yet. It is saved in Windows Credential Manager, never in a file.";
    }

    private bool _checking;

    private async Task RefreshChatGptAsync()
    {
        if (_checking)
        {
            return;
        }

        _checking = true;
        try
        {
            var state = await CodexCli.StatusAsync(CancellationToken.None);
            ChatGptState.Text = state switch
            {
                CodexSignIn.NotInstalled => "Uses your ChatGPT plan, no API key. Needs OpenAI's Codex CLI: " + CodexCli.InstallCommand,
                CodexSignIn.ChatGpt => "Codex is signed in with ChatGPT. This uses that sign-in.",
                CodexSignIn.ApiKey => "Codex is signed in with an API key, not ChatGPT. Sign in again to use your plan.",
                CodexSignIn.SignedOut => "Not signed in. Uses your ChatGPT plan, no API key.",
                _ => "Couldn't read the Codex sign-in state.",
            };
            ChatGptButton.Content = state == CodexSignIn.ChatGpt ? "Use ChatGPT via Codex" : "Sign in to Codex";
            ChatGptButton.Tag = state;
        }
        finally
        {
            _checking = false;
        }
    }

    private bool _signingIn;

    private void ShowAccountState()
    {
        var signedIn = ChatGptSignIn.IsSignedIn;
        AccountButton.Content = signedIn ? "Sign out of ChatGPT" : "Add ChatGPT account";
        AccountState.Text = signedIn
            ? "Signed in. The model chatgpt-account: uses your plan; Nosedive keeps the login in Windows Credential Manager."
            : "Opens OpenAI's sign-in in your browser. Nosedive keeps the login and renews it; no Codex needed.";
    }

    private async void OnAccount(object sender, RoutedEventArgs e)
    {
        if (_signingIn)
        {
            return;
        }

        if (ChatGptSignIn.IsSignedIn)
        {
            _signingIn = true;
            AccountButton.IsEnabled = false;
            try
            {
                await ChatGptSignIn.SignOutAsync();
            }
            finally
            {
                _signingIn = false;
                AccountButton.IsEnabled = true;
            }

            if (ProviderBox.Text.StartsWith("chatgpt-account", StringComparison.OrdinalIgnoreCase))
            {
                ProviderBox.Text = "fake:demo";
            }

            ShowAccountState();
            return;
        }

        // Naming is Nosedive's own step, before OpenAI's page (whose name box isn't shared back).
        var naming = new NameDialog(WakeWordBox.Text.Trim().Length > 0 ? WakeWordBox.Text.Trim() : "Nosedive", beforeSignIn: true) { Owner = this };
        if (naming.ShowDialog() != true)
        {
            return;
        }

        WakeWordBox.Text = naming.ChosenName;
        HandsFreeBox.IsChecked = true;
        _app?.Rename(naming.ChosenName);
        _original = _original with { WakeWord = naming.ChosenName, HandsFree = true, NameChosen = true };
        _signingIn = true;
        AccountButton.IsEnabled = false;
        AccountState.Text = "Finish the sign-in in your browser…";
        ErrorText.Text = "";
        try
        {
            await ChatGptSignIn.SignInAsync(CancellationToken.None);
            ProviderBox.Text = "chatgpt-account:";
            Activate();
            ErrorText.Foreground = System.Windows.Media.Brushes.SteelBlue;
            ErrorText.Text = $"Signed in. It answers to \"{naming.ChosenName}\".";
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Net.Http.HttpRequestException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException or IOException or KeyNotFoundException or FormatException or System.Security.Cryptography.CryptographicException or UnauthorizedAccessException)
        {
            ErrorText.Foreground = System.Windows.Media.Brushes.OrangeRed;
            ErrorText.Text = ex.Message;
        }
        finally
        {
            _signingIn = false;
            AccountButton.IsEnabled = true;
            ShowAccountState();
        }
    }

    private void OnChatGpt(object sender, RoutedEventArgs e)
    {
        if (ChatGptButton.Tag is CodexSignIn.ChatGpt)
        {
            ProviderBox.Text = "chatgpt:";
            return;
        }

        if (ChatGptButton.Tag is CodexSignIn.NotInstalled)
        {
            ErrorText.Text = "Install the Codex CLI first (needs Node.js): " + CodexCli.InstallCommand;
            return;
        }

        try
        {
            CodexCli.StartLogin();
            ProviderBox.Text = "chatgpt:";
            ChatGptState.Text = "Finish the sign-in in your browser, then come back here.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ErrorText.Text = ex.Message;
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        ErrorText.Foreground = System.Windows.Media.Brushes.OrangeRed;
        if (!ProviderSpec.TryParse(ProviderBox.Text, out var spec, out var error) || spec is null)
        {
            ErrorText.Text = error;
            return;
        }

        if (!int.TryParse(PortBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
            !double.TryParse(FpsBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var fps) ||
            !int.TryParse(ConfirmBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var confirm))
        {
            ErrorText.Text = "Port, frames per second and the confirmation time must be numbers.";
            return;
        }

        var scope = (CaptureScopeKind)Math.Max(0, ScopeBox.SelectedIndex);
        var arg = ScopeArgBox.Text.Trim();
        uint monitor = 1;
        if (scope == CaptureScopeKind.Monitor && !uint.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out monitor))
        {
            ErrorText.Text = "Enter the monitor number (1 is the primary).";
            return;
        }

        if (scope == CaptureScopeKind.AppWindow && arg.Length == 0)
        {
            ErrorText.Text = "Enter the app's process name, for example notepad.";
            return;
        }

        var hotkey = SelectedHotkey ?? (_original.PushToTalkModifiers, _original.PushToTalkKey);
        if ((hotkey.Modifiers != _original.PushToTalkModifiers || hotkey.Key != _original.PushToTalkKey) && _app?.HotkeyAvailable(hotkey.Modifiers, hotkey.Key) == false)
        {
            ErrorText.Text = $"{HotkeyNames.Describe(hotkey.Modifiers, hotkey.Key)} is taken by another app. Pick other push-to-talk keys.";
            return;
        }
        var speech = SpeechBox.Text.Trim();
        if (speech.Length == 0 || !speech.Contains(':', StringComparison.Ordinal))
        {
            ErrorText.Text = "Speech-to-text is vendor:model, for example parakeet:v3.";
            return;
        }

        var wakeWord = WakeWordBox.Text.Trim();
        if (HandsFreeBox.IsChecked == true && (wakeWord.Length is 0 or > 40 || !wakeWord.Any(char.IsLetter)))
        {
            ErrorText.Text = "Give it a name to answer to, for example Nosedive.";
            return;
        }

        if (wakeWord.Length == 0)
        {
            wakeWord = "Nosedive";
        }

        if (KeyBox.Password.Length > 0)
        {
            if (!spec.NeedsApiKey)
            {
                ErrorText.Text = "This model doesn't use a key.";
                return;
            }

            CredentialStore.Save(spec.Vendor, KeyBox.Password);
            KeyBox.Clear();
        }

        Result = _original with
        {
            Provider = spec.ToString(),
            ManageBrain = ManageBrainBox.IsChecked == true,
            BrainExecutable = BrainExeBox.Text.Trim().Length > 0 ? BrainExeBox.Text.Trim() : "uv",
            BrainWorkingDirectory = BrainDirBox.Text.Trim().Length > 0 ? BrainDirBox.Text.Trim() : null,
            BrainPort = port,
            CaptureScope = scope,
            MonitorId = monitor,
            AppProcessName = scope == CaptureScopeKind.AppWindow ? arg : _original.AppProcessName,
            MaxFramesPerSecond = fps,
            DryRun = DryRunBox.IsChecked != false,
            ConfirmTimeoutSeconds = confirm,
            PushToTalkModifiers = hotkey.Modifiers,
            PushToTalkKey = hotkey.Key,
            SpeechToText = speech,
            HandsFree = HandsFreeBox.IsChecked == true,
            WakeWord = wakeWord,
            NameChosen = _original.NameChosen || wakeWord != _original.WakeWord,
        };
        DialogResult = true;
    }

    // ---------------------------------------------------------------- voice

    private void FillHotkeys(uint selectedModifiers, uint selectedKey)
    {
        var hotkeys = HotkeyNames.Presets.ToList();
        if (!hotkeys.Contains((selectedModifiers, selectedKey)))
        {
            hotkeys.Insert(0, (selectedModifiers, selectedKey));
        }

        HotkeyBox.Items.Clear();
        foreach (var (m, k) in hotkeys)
        {
            var free = _app?.HotkeyAvailable(m, k) ?? true;
            HotkeyBox.Items.Add(new ComboBoxItem { Content = HotkeyNames.Describe(m, k) + (free ? "" : " (taken)"), Tag = (m, k) });
        }

        HotkeyBox.SelectedIndex = hotkeys.IndexOf((selectedModifiers, selectedKey));
        ShowHotkeyState();
    }

    private (uint Modifiers, uint Key)? SelectedHotkey =>
        HotkeyBox.SelectedItem is ComboBoxItem { Tag: ValueTuple<uint, uint> picked } ? (picked.Item1, picked.Item2) : null;

    private void ShowHotkeyState()
    {
        if (SelectedHotkey is not { } h)
        {
            HotkeyState.Text = "";
            return;
        }

        HotkeyState.Text = _app?.HotkeyAvailable(h.Modifiers, h.Key) == false
            ? "Another app uses these keys. Pick or record others."
            : $"Hold {HotkeyNames.Describe(h.Modifiers, h.Key)} and speak; let go to send.";
    }

    private void OnRecorderFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        HotkeyRecorder.Text = "Press the keys now…";
        HotkeyRecorder.Foreground = System.Windows.Media.Brushes.Black;
    }

    private void OnRecorderBlur(object sender, KeyboardFocusChangedEventArgs e)
    {
        HotkeyRecorder.Text = "Or click here and press your own";
        HotkeyRecorder.Foreground = System.Windows.Media.Brushes.Gray;
    }

    private void OnRecordHotkey(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return; // wait for the key that goes with them
        }

        if (key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = false; // let Tab move on
            return;
        }

        uint modifiers = 0;
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Control))
        {
            modifiers |= HotkeyNames.Ctrl;
        }

        if (mods.HasFlag(ModifierKeys.Alt))
        {
            modifiers |= HotkeyNames.Alt;
        }

        if (mods.HasFlag(ModifierKeys.Shift))
        {
            modifiers |= HotkeyNames.Shift;
        }

        if (mods.HasFlag(ModifierKeys.Windows))
        {
            modifiers |= HotkeyNames.Win;
        }

        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (HotkeyNames.Problem(modifiers, vk) is { } problem)
        {
            HotkeyState.Text = problem;
            return;
        }

        if (_app?.HotkeyAvailable(modifiers, vk) == false)
        {
            HotkeyState.Text = $"{HotkeyNames.Describe(modifiers, vk)} is taken by another app. Try another.";
            return;
        }

        FillHotkeys(modifiers, vk);
        HotkeyState.Text = $"{HotkeyNames.Describe(modifiers, vk)} is free. Save to use it.";
    }

    private bool _speechChecking;

    private async Task RefreshSpeechAsync()
    {
        var spec = SpeechBox.Text.Trim();
        if (_download is not null)
        {
            return;
        }

        if (SpeechModels.Find(spec) is not { } model)
        {
            SpeechButton.Visibility = Visibility.Collapsed;
            SpeechState.Text = spec.StartsWith("openai:", StringComparison.Ordinal) ? "Uses your OpenAI API key (stored with an openai: model)." : "";
            return;
        }

        SpeechButton.Visibility = Visibility.Visible;
        SpeechButton.Content = "Download";
        SpeechState.Text = model.Describe();
        if (_speechChecking)
        {
            return;
        }

        _speechChecking = true;
        try
        {
            var state = await SpeechSetup.StatusAsync(BrainExecutable, BrainDirectory, spec, CancellationToken.None);
            if (_download is not null)
            {
                return;
            }

            if (SpeechBox.Text.Trim() != spec)
            {
                _speechChecking = false;
                await RefreshSpeechAsync(); // the choice changed while checking: check the new one
                return;
            }

            if (state == SpeechModelState.Ready)
            {
                SpeechButton.Visibility = Visibility.Collapsed;
                SpeechState.Text = $"{model.Name} is installed. Voice runs on this PC.";
            }
            else
            {
                SpeechState.Text = model.Describe() + (state == SpeechModelState.Missing ? ". Not downloaded yet." : ". Download sets up the speech engine too.");
            }
        }
        finally
        {
            _speechChecking = false;
        }
    }

    private string BrainExecutable => BrainExeBox.Text.Trim().Length > 0 ? BrainExeBox.Text.Trim() : "uv";

    private string? BrainDirectory => BrainDirBox.Text.Trim().Length > 0 ? BrainDirBox.Text.Trim() : null;

    private async void OnSpeechDownload(object sender, RoutedEventArgs e)
    {
        if (_download is not null)
        {
            await _download.CancelAsync();
            return;
        }

        var spec = SpeechBox.Text.Trim();
        if (SpeechModels.Find(spec) is null)
        {
            return;
        }

        if (_app is not null && await _app.FreeBrainForSpeechSetupAsync() is { } busy)
        {
            SpeechState.Text = busy;
            return;
        }

        _download = new CancellationTokenSource();
        SpeechButton.Content = "Cancel";
        SpeechBox.IsEnabled = false;
        SpeechProgress.Visibility = Visibility.Visible;
        SpeechProgress.IsIndeterminate = true;
        var progress = new Progress<SpeechSetup.Step>(step =>
        {
            SpeechState.Text = step.Text;
            SpeechProgress.IsIndeterminate = step.Fraction is null;
            SpeechProgress.Value = step.Fraction ?? 0;
        });
        try
        {
            var error = await SpeechSetup.InstallAsync(BrainExecutable, BrainDirectory, spec, progress, _download.Token);
            if (error is null)
            {
                if (_app is not null)
                {
                    _original = _app.SpeechReady(spec);
                    FillHotkeys(_original.PushToTalkModifiers, _original.PushToTalkKey);
                }

                SpeechButton.Visibility = Visibility.Collapsed;
                SpeechState.Text = $"Voice is ready: hold {HotkeyNames.Describe(_original.PushToTalkModifiers, _original.PushToTalkKey)} and speak. Saved.";
            }
            else
            {
                SpeechButton.Content = "Retry";
                SpeechState.Text = error;
            }
        }
        catch (OperationCanceledException)
        {
            SpeechButton.Content = "Download";
            SpeechState.Text = "Download cancelled.";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            SpeechButton.Content = "Retry";
            SpeechState.Text = "Couldn't run the brain command: " + ex.Message;
        }
        finally
        {
            _download.Dispose();
            _download = null;
            SpeechBox.IsEnabled = true;
            SpeechProgress.Visibility = Visibility.Collapsed;
        }
    }
}
