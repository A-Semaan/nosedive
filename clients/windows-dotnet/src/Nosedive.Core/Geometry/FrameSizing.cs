namespace Nosedive.Core.Geometry;

/// <summary>How big a sent frame is: the captured region downscaled to at most <c>maxLongEdge</c>, keeping the aspect ratio.</summary>
public static class FrameSizing
{
    /// <summary>Upstream clients send at most 1920 pixels wide.</summary>
    public const int DefaultMaxLongEdge = 1920;

    public static (int Width, int Height) Fit(int sourceWidth, int sourceHeight, int maxLongEdge = DefaultMaxLongEdge)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceHeight, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLongEdge, 64);

        var longEdge = Math.Max(sourceWidth, sourceHeight);
        if (longEdge <= maxLongEdge)
        {
            return (sourceWidth, sourceHeight);
        }

        var scale = (double)maxLongEdge / longEdge;
        return (Math.Max(1, (int)Math.Round(sourceWidth * scale)), Math.Max(1, (int)Math.Round(sourceHeight * scale)));
    }
}
