namespace Nosedive.Core.Geometry;

/// <summary>How the pixels of one sent frame map to the desktop: the frame shows <see cref="Region"/>, scaled to Width x Height.</summary>
public readonly record struct FrameMapping(PhysicalRect Region, int Width, int Height)
{
    public bool ContainsPixel(long px, long py) => px >= 0 && py >= 0 && px < Width && py < Height;
}
