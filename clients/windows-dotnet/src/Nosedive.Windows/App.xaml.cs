using System.Windows;
using System.Windows.Threading;

namespace Nosedive.Windows;

/// <summary>Single-instance tray app. The <see cref="AppController"/> owns everything else.</summary>
public partial class App : Application
{
    private const string InstanceName = @"Local\Nosedive.Windows.SingleInstance";
    private Mutex? _instance;
    private AppController? _controller;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _instance = new Mutex(initiallyOwned: true, InstanceName, out var first);
        if (!first)
        {
            Views.ChoiceDialog.Tell(null, "Nosedive is already running", "Look for its icon in the notification area, next to the clock.");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUnhandled;
        _controller = new AppController(Dispatcher);
        _controller.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _controller?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Fail safe: an unexpected UI error stops the agent (lets go of keys, disconnects) and is reported.
        _controller?.Stop("an unexpected error: " + e.Exception.Message);
        Views.ChoiceDialog.Tell(null, "Nosedive stopped", e.Exception.Message);
        e.Handled = true;
    }
}
