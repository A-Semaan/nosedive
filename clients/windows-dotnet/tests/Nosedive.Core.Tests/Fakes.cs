using System.Collections.Concurrent;
using System.Threading.Channels;
using Nosedive.Core.Accessibility;
using Nosedive.Core.Commands;
using Nosedive.Core.Geometry;
using Nosedive.Core.Protocol;
using Nosedive.Core.Safety;
using Nosedive.Core.Session;

namespace Nosedive.Core.Tests;

/// <summary>An in-memory brain connection: tests push brain messages and read what the client sent.</summary>
internal sealed class FakeTransport : IBrainTransport
{
    private readonly Channel<IncomingMessage> _incoming = Channel.CreateUnbounded<IncomingMessage>();

    public ConcurrentQueue<string> SentText { get; } = new();

    public ConcurrentQueue<byte[]> SentBinary { get; } = new();

    public bool Aborted { get; private set; }

    /// <summary>Runs once at the start of the next send, before it is checked (to race a stop with it).</summary>
    public Action? BeforeSend { get => _beforeSend; set => _beforeSend = value; }

    private Action? _beforeSend;

    public void Push(string type, object data, string session = "s_1") =>
        _incoming.Writer.TryWrite(new IncomingText(ProtocolJson.Encode(type, session, 0, Guid.NewGuid().ToString("N"), data)));

    public IEnumerable<BrainMessage> Sent(string type) =>
        SentText.Select(t => System.Text.Json.JsonDocument.Parse(t).RootElement)
            .Where(e => e.GetProperty("type").GetString() == type)
            .Select(e => new BrainMessage(new EnvelopeHeader(type, null, null, 0), null, e.GetProperty("data").Clone()));

    public Task SendTextAsync(string text, CancellationToken ct)
    {
        Interlocked.Exchange(ref _beforeSend, null)?.Invoke();
        if (Aborted)
        {
            throw new System.Net.WebSockets.WebSocketException("aborted");
        }

        SentText.Enqueue(text);
        return Task.CompletedTask;
    }

    public Task SendBinaryAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        SentBinary.Enqueue(data.ToArray());
        return Task.CompletedTask;
    }

    public async Task<IncomingMessage> ReceiveAsync(CancellationToken ct) => await _incoming.Reader.ReadAsync(ct);

    public void Abort()
    {
        Aborted = true;
        _incoming.Writer.TryWrite(new IncomingClosed("aborted"));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A screen that never captures the real one: a fixed JPEG of a fixed region.</summary>
internal sealed class FakeScreen(int width = 1280, int height = 800) : IScreenSource
{
    private readonly byte[] _jpeg = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "frame.jpg"));

    public int Captures { get; private set; }

    public DisplayLayout GetLayout() => DisplayLayout.Create([(new PhysicalRect(0, 0, width, height), 1.0, true, "fake")]);

    public Task<CapturedFrame?> CaptureAsync(CaptureScope scope, int maxLongEdge, CancellationToken ct)
    {
        Captures++;
        return Task.FromResult<CapturedFrame?>(new CapturedFrame(_jpeg, width, height, new PhysicalRect(0, 0, width, height), 1, 1));
    }
}

/// <summary>An input backend that records instead of posting. Dry-run tests assert it is never called.</summary>
internal sealed class RecordingInput : IInputSink
{
    private readonly HeldInput _held = new();

    public List<PlannedEvent> Posted { get; } = [];

    public int LetGoCalls { get; private set; }

    public string Name => "recording";

    public IReadOnlyList<string> Held => _held.Names();

    public Task<string> PostAsync(IReadOnlyList<PlannedEvent> events, SessionMode mode, TargetApp? target, CancellationToken ct)
    {
        foreach (var e in events)
        {
            Posted.Add(e);
            _held.Apply(e);
        }

        return Task.FromResult(ObservedVia.HidEvents);
    }

    public IReadOnlyList<string> LetGo()
    {
        LetGoCalls++;
        var names = _held.Names();
        _held.Clear();
        return names;
    }

    public IReadOnlyList<string> ReleaseAll() => LetGo();

    public PhysicalPoint PointerPosition() => new(0, 0);
}

internal sealed class RecordingObserver : ISessionObserver
{
    public ConcurrentQueue<ActionPreview> Actions { get; } = new();
    public ConcurrentQueue<string> Labels { get; } = new();
    public ConcurrentQueue<string> Said { get; } = new();
    public ConcurrentQueue<TaskUpdated> Tasks { get; } = new();
    public ConcurrentQueue<string> Errors { get; } = new();
    public ConcurrentQueue<string> Stops { get; } = new();

    public void OnConnected(SessionCreated created) { }
    public void OnLabel(string label, string? detail) => Labels.Enqueue(label);
    public void OnSay(string text) => Said.Enqueue(text);
    public void OnTask(TaskUpdated task) => Tasks.Enqueue(task);
    public void OnError(string code, string message) => Errors.Enqueue($"{code}: {message}");
    public void OnAction(ActionPreview preview) => Actions.Enqueue(preview);
    public void OnTarget(PhysicalPoint point) { }
    public void OnInk(InkDraw ink, FrameMapping? mapping) { }
    public void OnStopped(string reason) => Stops.Enqueue(reason);
    public void OnNotice(string message) { }
}

internal sealed class ScriptedPrompter(bool answer) : IConfirmationPrompter
{
    public ConcurrentQueue<ConfirmationPrompt> Asked { get; } = new();

    public Task<bool> AskAsync(ConfirmationPrompt prompt, CancellationToken cancellationToken)
    {
        Asked.Enqueue(prompt);
        return Task.FromResult(answer);
    }
}

internal static class Wait
{
    public static async Task Until(Func<bool> condition, int timeoutMs = 10_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("condition not met in time");
            }

            await Task.Delay(20);
        }
    }
}
