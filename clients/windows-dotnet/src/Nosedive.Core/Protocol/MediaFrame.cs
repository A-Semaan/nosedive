using System.Buffers.Binary;

namespace Nosedive.Core.Protocol;

/// <summary>Binary media kinds (<c>x-media.kinds</c>).</summary>
public enum MediaKind : byte
{
    /// <summary>Client to brain: one JPEG screen frame.</summary>
    ScreenFrame = 1,

    /// <summary>Client to brain: PCM16 little-endian, 24 kHz mono.</summary>
    AudioIn = 2,

    /// <summary>Brain to client: PCM16 little-endian, 24 kHz mono agent voice.</summary>
    VoiceOut = 3,
}

/// <summary>
/// Binary frames: <c>[kind u8][ts f64][seq u32]</c> big-endian (Python <c>struct ">BdI"</c>, 13 bytes), then the payload.
/// </summary>
public static class MediaFrame
{
    public const int HeaderBytes = 13;

    /// <summary>PCM sample rate for <see cref="MediaKind.AudioIn"/> and <see cref="MediaKind.VoiceOut"/>.</summary>
    public const int AudioSampleRate = 24_000;

    public static byte[] Encode(MediaKind kind, double ts, uint seq, ReadOnlySpan<byte> payload)
    {
        var buffer = new byte[HeaderBytes + payload.Length];
        buffer[0] = (byte)kind;
        BinaryPrimitives.WriteDoubleBigEndian(buffer.AsSpan(1, 8), ts);
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(9, 4), seq);
        payload.CopyTo(buffer.AsSpan(HeaderBytes));
        return buffer;
    }

    public static (MediaKind Kind, double Ts, uint Seq, ReadOnlyMemory<byte> Payload) Decode(ReadOnlyMemory<byte> frame)
    {
        if (frame.Length < HeaderBytes)
        {
            throw new ProtocolException("short media frame");
        }

        var span = frame.Span;
        var kind = (MediaKind)span[0];
        if (!Enum.IsDefined(kind))
        {
            throw new ProtocolException("unknown media kind");
        }

        var ts = BinaryPrimitives.ReadDoubleBigEndian(span.Slice(1, 8));
        if (!double.IsFinite(ts) || ts < 0)
        {
            throw new ProtocolException("invalid media timestamp");
        }

        var seq = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(9, 4));
        return (kind, ts, seq, frame[HeaderBytes..]);
    }
}
