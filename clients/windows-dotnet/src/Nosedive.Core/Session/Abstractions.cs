using Nosedive.Core.Accessibility;
using Nosedive.Core.Commands;
using Nosedive.Core.Geometry;
using Nosedive.Core.Protocol;

namespace Nosedive.Core.Session;

/// <summary>A message from the brain's WebSocket.</summary>
public abstract record IncomingMessage;

public sealed record IncomingText(string Text) : IncomingMessage;

public sealed record IncomingBinary(ReadOnlyMemory<byte> Data) : IncomingMessage;

public sealed record IncomingClosed(string? Reason) : IncomingMessage;

public interface IBrainTransport : IAsyncDisposable
{
    Task SendTextAsync(string text, CancellationToken ct);

    Task SendBinaryAsync(ReadOnlyMemory<byte> data, CancellationToken ct);

    /// <summary>Waits for the next message; returns <see cref="IncomingClosed"/> when the socket closes.</summary>
    Task<IncomingMessage> ReceiveAsync(CancellationToken ct);

    /// <summary>Close immediately (the kill switch). Safe to call from any thread, more than once.</summary>
    void Abort();
}

/// <summary>One captured frame, already downscaled and JPEG-encoded.</summary>
public sealed record CapturedFrame(byte[] Jpeg, int Width, int Height, PhysicalRect Region, uint DisplayId, int Windows);

public interface IScreenSource
{
    /// <summary>The current monitor layout (refreshed on every call: monitors come and go).</summary>
    DisplayLayout GetLayout();

    /// <summary>Capture one frame of the scope, or null when there's nothing to share (window gone, minimized, foreign).</summary>
    Task<CapturedFrame?> CaptureAsync(CaptureScope scope, int maxLongEdge, CancellationToken ct);
}

/// <summary>Posts input (drive and background modes). Never called in dry-run or guide.</summary>
public interface IInputSink
{
    string Name { get; }

    /// <summary>What the agent holds now (names for client.state and the NACK).</summary>
    IReadOnlyList<string> Held { get; }

    /// <summary>Post events; returns <c>observed.via</c>. Throws <see cref="InputRefusedException"/> with a protocol error code.</summary>
    Task<string> PostAsync(IReadOnlyList<PlannedEvent> events, SessionMode mode, TargetApp? target, CancellationToken ct);

    /// <summary>Let go of everything held (moving a held button back first). Returns what was released.</summary>
    IReadOnlyList<string> LetGo();

    /// <summary>The brain's own <c>release all</c>: everything up where the pointer is.</summary>
    IReadOnlyList<string> ReleaseAll();

    PhysicalPoint PointerPosition();
}

public enum AxActionKind
{
    Press,
    Focus,
    Insert,
}

public sealed record AxAction(AxActionKind Kind, string? Text = null);

public interface IAccessibilitySource
{
    /// <summary>The target's UI Automation tree (bounded by a timeout; slow or empty trees return what was read).</summary>
    Task<IReadOnlyList<AxNode>> SnapshotAsync(TargetApp target, CancellationToken ct);

    /// <summary>Act on an element via UIA patterns without moving the pointer. Returns <c>observed.via</c>.</summary>
    Task<string> ActAsync(TargetApp target, AxNode element, AxAction action, bool background, CancellationToken ct);

    /// <summary>The focused element of the target (role and title only, never a value), for the brain's safety gate.</summary>
    Task<AxFocus?> FocusedAsync(TargetApp target, CancellationToken ct);
}

/// <summary>Opens apps for <c>open "Name"</c> in acting modes.</summary>
public interface IAppLauncher
{
    Task<string> OpenAsync(string target, CancellationToken ct);
}

/// <summary>What the UI shows. Called on the session's loop; implementations marshal to the UI thread.</summary>
public interface ISessionObserver
{
    void OnConnected(SessionCreated created);

    void OnLabel(string label, string? detail);

    void OnSay(string text);

    void OnTask(TaskUpdated task);

    void OnError(string code, string message);

    /// <summary>A command was planned without posting anything (dry-run), or is about to run: the overlay shows it.</summary>
    void OnAction(ActionPreview preview);

    /// <summary>The brain is about to act at a point (safety check started): the overlay can fly there.</summary>
    void OnTarget(PhysicalPoint point);

    void OnInk(InkDraw ink, FrameMapping? mapping);

    void OnStopped(string reason);

    void OnNotice(string message);
}

/// <summary>What the overlay draws for one command.</summary>
public sealed record ActionPreview(
    string CmdId,
    string Line,
    ParsedLine Parsed,
    IReadOnlyList<PlannedEvent> Events,
    PhysicalRect? ElementBounds,
    bool DryRun);

public sealed class InputRefusedException(string code, string? message = null) : Exception(message ?? code)
{
    public string Code { get; } = code;
}
