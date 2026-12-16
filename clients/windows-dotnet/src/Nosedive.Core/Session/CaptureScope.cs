namespace Nosedive.Core.Session;

/// <summary>
/// An app instance the session is bound to: process id plus its creation time, so a reused
/// pid never inherits the binding. <see cref="Name"/> is what the brain sees (<c>target_app</c>).
/// </summary>
public sealed record TargetApp(int ProcessId, long ProcessStartTicks, string Name, nint WindowHandle);

/// <summary>What the client captures and shares. Full screen of the primary monitor is the default.</summary>
public abstract record CaptureScope
{
    public static CaptureScope Default => new MonitorScope(1);

    /// <summary>Non-null when the session is bound to one app (Private mode): element tables, background acting.</summary>
    public virtual TargetApp? Target => null;

    public abstract string Describe();
}

/// <summary>One monitor, by protocol display id (1 = primary).</summary>
public sealed record MonitorScope(uint DisplayId) : CaptureScope
{
    public override string Describe() => DisplayId == 1 ? "primary monitor" : $"monitor {DisplayId}";
}

/// <summary>Every monitor, stitched into one frame over the virtual screen.</summary>
public sealed record AllMonitorsScope : CaptureScope
{
    public override string Describe() => "all monitors";
}

/// <summary>One app's window (Private mode). Fails closed: no window, no frame.</summary>
public sealed record WindowScope(TargetApp App) : CaptureScope
{
    public override TargetApp? Target => App;

    public override string Describe() => $"the {App.Name} window only";
}
