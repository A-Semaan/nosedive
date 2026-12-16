using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Nosedive.Core.Brain;
using Nosedive.Windows.Security;
using Nosedive.Windows.Settings;
using Nosedive.Windows.Shell;

namespace Nosedive.Windows.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _original;

    public SettingsWindow(AppSettings settings)
    {
        _original = settings;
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
        ProviderBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => ShowKeyState()));
        ShowKeyState();
        Loaded += async (_, _) => await RefreshChatGptAsync();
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
                CodexSignIn.ChatGpt => "Signed in with ChatGPT. Choose chatgpt: as the model to use your plan.",
                CodexSignIn.ApiKey => "Codex is signed in with an API key, not ChatGPT. Sign in again to use your plan.",
                CodexSignIn.SignedOut => "Not signed in. Uses your ChatGPT plan, no API key.",
                _ => "Couldn't read the Codex sign-in state.",
            };
            ChatGptButton.Content = state == CodexSignIn.ChatGpt ? "Use ChatGPT" : "Sign in with ChatGPT";
            ChatGptButton.Tag = state;
        }
        finally
        {
            _checking = false;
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
        };
        DialogResult = true;
    }
}
