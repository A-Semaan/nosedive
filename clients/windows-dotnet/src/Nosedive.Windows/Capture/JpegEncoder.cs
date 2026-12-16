using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nosedive.Core.Geometry;

namespace Nosedive.Windows.Capture;

/// <summary>BGRA pixels to a downscaled JPEG (WPF imaging, which wraps WIC). Safe off the UI thread.</summary>
internal static class JpegEncoder
{
    public static (byte[] Jpeg, int Width, int Height) Encode(byte[] bgra, int width, int height, int stride, int maxLongEdge, int quality = 80)
    {
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, stride);
        var (w, h) = FrameSizing.Fit(width, height, maxLongEdge);
        BitmapSource scaled = source;
        if (w != width || h != height)
        {
            scaled = new TransformedBitmap(source, new ScaleTransform((double)w / width, (double)h / height));
        }

        scaled.Freeze();
        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(scaled));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return (ms.ToArray(), scaled.PixelWidth, scaled.PixelHeight);
    }

    /// <summary>Copy <paramref name="src"/> into a larger canvas at an offset (stitching monitors).</summary>
    public static void Blit(byte[] src, int srcWidth, int srcHeight, int srcStride, byte[] dst, int dstStride, int x, int y)
    {
        for (var row = 0; row < srcHeight; row++)
        {
            Buffer.BlockCopy(src, row * srcStride, dst, ((y + row) * dstStride) + (x * 4), srcWidth * 4);
        }
    }

    public static Int32Rect Unused => Int32Rect.Empty;
}
