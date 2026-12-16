namespace Nosedive.Core.Brain;

/// <summary>Exponential backoff with full jitter for reconnecting to the brain.</summary>
public sealed class ReconnectPolicy(TimeSpan initial, TimeSpan max, Func<double>? random = null)
{
    private readonly Func<double> _random = random ?? Random.Shared.NextDouble;

    public static ReconnectPolicy Default => new(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(30));

    public int Attempt { get; private set; }

    /// <summary>The delay before the next attempt: up to initial * 2^attempt, capped at max, never below initial/2.</summary>
    public TimeSpan NextDelay()
    {
        var ceiling = Math.Min(max.TotalMilliseconds, initial.TotalMilliseconds * Math.Pow(2, Math.Min(Attempt, 20)));
        Attempt++;
        var floor = initial.TotalMilliseconds / 2;
        return TimeSpan.FromMilliseconds(floor + ((ceiling - floor) * _random()));
    }

    /// <summary>Call after a session ran long enough to count as healthy.</summary>
    public void Reset() => Attempt = 0;
}
