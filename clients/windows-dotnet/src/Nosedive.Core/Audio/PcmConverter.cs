using System.Buffers.Binary;

namespace Nosedive.Core.Audio;

/// <summary>
/// Converts microphone samples to the protocol's audio format: PCM16 little-endian, 24 kHz, mono.
/// Linear interpolation is plenty for speech-to-text; the converter keeps its phase across calls
/// so chunk boundaries don't click.
/// </summary>
public sealed class PcmConverter
{
    public const int TargetRate = 24_000;

    private readonly int _sourceRate;
    private readonly int _channels;
    private readonly double _step;
    private double _position; // in source frames, relative to the start of the pending buffer
    private float _previous;
    private bool _hasPrevious;

    public PcmConverter(int sourceRate, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceRate, 8_000);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        _sourceRate = sourceRate;
        _channels = channels;
        _step = (double)sourceRate / TargetRate;
    }

    public int SourceRate => _sourceRate;

    /// <summary>Interleaved float samples in [-1, 1] to PCM16 mono at 24 kHz.</summary>
    public byte[] Convert(ReadOnlySpan<float> interleaved)
    {
        var frames = interleaved.Length / _channels;
        var mono = new float[frames + 1];
        var offset = 0;
        if (_hasPrevious)
        {
            mono[0] = _previous;
            offset = 1;
        }

        for (var f = 0; f < frames; f++)
        {
            var sum = 0f;
            for (var c = 0; c < _channels; c++)
            {
                sum += interleaved[(f * _channels) + c];
            }

            mono[f + offset] = sum / _channels;
        }

        var count = frames + offset;
        var output = new List<short>((int)(frames / _step) + 2);
        while (_position + 1 < count)
        {
            var i = (int)_position;
            var frac = _position - i;
            var s = (float)((mono[i] * (1 - frac)) + (mono[i + 1] * frac));
            output.Add(ToPcm16(s));
            _position += _step;
        }

        if (count > 0)
        {
            _previous = mono[count - 1];
            _hasPrevious = true;
            _position -= count - 1;
        }

        var bytes = new byte[output.Count * 2];
        for (var i = 0; i < output.Count; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), output[i]);
        }

        return bytes;
    }

    /// <summary>PCM16 interleaved input (e.g. a WASAPI shared-mode 16-bit device) to the protocol format.</summary>
    public byte[] ConvertPcm16(ReadOnlySpan<byte> pcm16)
    {
        var samples = new float[pcm16.Length / 2];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm16.Slice(i * 2, 2)) / 32768f;
        }

        return Convert(samples);
    }

    public void Reset()
    {
        _position = 0;
        _hasPrevious = false;
        _previous = 0;
    }

    private static short ToPcm16(float s) => (short)Math.Clamp(Math.Round(s * 32767f), short.MinValue, short.MaxValue);
}
