using Nosedive.Core.Brain;
using Nosedive.Core.Logging;
using Nosedive.Core.Protocol;
using Nosedive.Core.Safety;
using Nosedive.Core.Session;

namespace Nosedive.Core.Tests;

public sealed class SupervisorTests
{
    [Fact]
    public async Task Escape_twice_ends_the_supervisor_and_it_never_reconnects()
    {
        var connects = 0;
        ClientSession? created = null;
        var obs = new RecordingObserver();
        var supervisor = new SessionSupervisor(
            new Uri("ws://127.0.0.1:1/v1/session"),
            transport => created = new ClientSession(new SessionOptions(), transport, new FakeScreen(), obs, new TrafficLog(), null),
            obs,
            new ReconnectPolicy(TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(2)),
            (_, _) =>
            {
                connects++;
                var t = new FakeTransport();
                t.Push(EventTypes.SessionCreated, new SessionCreated { Session = "s_1", Brain = "freefall/0.2", Provider = "fake:demo" });
                return Task.FromResult<IBrainTransport>(t);
            });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var run = supervisor.RunAsync(cts.Token);
        await Wait.Until(() => supervisor.Current is { SessionId: not null });
        created!.OnUserInput(UserInputEvent.Escape(1.0));
        created.OnUserInput(UserInputEvent.Escape(1.2));
        await run;

        Assert.True(supervisor.Killed);
        Assert.Equal(1, connects);
        Assert.False(cts.IsCancellationRequested);
    }
}
