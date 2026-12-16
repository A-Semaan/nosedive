namespace Nosedive.Core.Safety;

/// <summary>Esc pressed twice within a second stops everything. Once tripped it stays tripped until <see cref="Reset"/>.</summary>
public sealed class KillSwitch
{
    public const double WindowSeconds = 1.0;
    private double? _lastEscape;

    public string? Reason { get; private set; }

    public bool Tripped => Reason is not null;

    /// <summary>Returns true when this Esc is the second within the window.</summary>
    public bool OnEscape(double t)
    {
        if (_lastEscape is { } last && t - last >= 0 && t - last <= WindowSeconds)
        {
            Trip("Esc pressed twice");
            _lastEscape = null;
            return true;
        }

        _lastEscape = t;
        return false;
    }

    public void Trip(string why) => Reason ??= why;

    public void Reset()
    {
        Reason = null;
        _lastEscape = null;
    }
}
