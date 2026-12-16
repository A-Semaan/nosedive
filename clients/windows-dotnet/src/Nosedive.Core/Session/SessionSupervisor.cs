using Nosedive.Core.Brain;
using Nosedive.Core.Logging;
using Nosedive.Core.Safety;

namespace Nosedive.Core.Session;

/// <summary>
/// Keeps a session connected: connects, runs, and reconnects with backoff when the brain
/// drops. Never reconnects after the kill switch: Esc twice means "stop", and only the user
/// starting a new session clears it.
/// </summary>
public sealed class SessionSupervisor(
    Uri brainUrl,
    Func<IBrainTransport, ClientSession> createSession,
    ISessionObserver observer,
    ReconnectPolicy? policy = null,
    Func<Uri, CancellationToken, Task<IBrainTransport>>? connect = null)
{
    private readonly ReconnectPolicy _policy = policy ?? ReconnectPolicy.Default;
    private readonly Func<Uri, CancellationToken, Task<IBrainTransport>> _connect =
        connect ?? (async (u, ct) => await WebSocketTransport.ConnectAsync(u, ct).ConfigureAwait(false));

    private volatile ClientSession? _current;

    public ClientSession? Current => _current;

    /// <summary>Set by the kill switch: the supervisor stops for good.</summary>
    public bool Killed { get; private set; }

    public void Kill(string reason)
    {
        Killed = true;
        _current?.EmergencyStop(reason);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !Killed)
        {
            IBrainTransport? transport = null;
            try
            {
                observer.OnLabel("Connecting", brainUrl.ToString());
                transport = await _connect(brainUrl, ct).ConfigureAwait(false);
                var session = createSession(transport);
                _current = session;
                await session.StartAsync(ct).ConfigureAwait(false);
                var started = DateTime.UtcNow;
                await session.RunAsync(ct).ConfigureAwait(false);
                if (DateTime.UtcNow - started > TimeSpan.FromSeconds(30))
                {
                    _policy.Reset();
                }

                if (session.EmergencyStopped)
                {
                    Killed = true;
                    return;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is BrainConnectionException or System.Net.WebSockets.WebSocketException or IOException or System.Net.Sockets.SocketException or TimeoutException or OperationCanceledException)
            {
                observer.OnError("connection", e.Message);
            }
            finally
            {
                var s = _current;
                _current = null;
                if (s?.EmergencyStopped == true)
                {
                    Killed = true;
                }

                if (s is not null)
                {
                    await s.DisposeAsync().ConfigureAwait(false);
                }
                else if (transport is not null)
                {
                    await transport.DisposeAsync().ConfigureAwait(false);
                }
            }

            if (Killed || ct.IsCancellationRequested)
            {
                return;
            }

            var delay = _policy.NextDelay();
            observer.OnLabel("Reconnecting", $"in {delay.TotalSeconds:0.0} s");
            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
