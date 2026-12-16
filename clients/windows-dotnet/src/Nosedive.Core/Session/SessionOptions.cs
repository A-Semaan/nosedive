using Nosedive.Core.Protocol;
using Nosedive.Core.Safety;

namespace Nosedive.Core.Session;

public sealed record SessionOptions
{
    /// <summary><c>client</c> in session.create.</summary>
    public string ClientName { get; init; } = "Nosedive.Windows/0.1";

    /// <summary>Dry-run unless the user switched this session to a live mode.</summary>
    public SessionMode Mode { get; init; } = SessionMode.DryRun;

    public bool DriveConsent { get; init; }

    public CaptureScope Scope { get; init; } = CaptureScope.Default;

    public int MaxFrameLongEdge { get; init; } = Geometry.FrameSizing.DefaultMaxLongEdge;

    /// <summary>Frame-rate cap for the capture loop.</summary>
    public double MaxFramesPerSecond { get; init; } = 2;

    /// <summary>The owner token of a brain this app started (null for a brain started by hand).</summary>
    public string? OwnerToken { get; init; }

    public TimeSpan ConfirmTimeout { get; init; } = ConfirmationBroker.DefaultTimeout;

    public TimeSpan AccessibilityTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Advertise mic audio (push-to-talk) to the brain.</summary>
    public bool Voice { get; init; } = true;
}
