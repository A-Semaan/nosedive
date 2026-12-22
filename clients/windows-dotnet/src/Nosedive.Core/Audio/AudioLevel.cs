namespace Nosedive.Core.Audio;

/// <summary>How loud a piece of PCM16 audio is, for the voice pill's waveform and the orb.</summary>
public static class AudioLevel
{
    /// <summary>
    /// Loudness of little-endian PCM16 mono audio from 0 (silence) to 1 (loud speech), on a
    /// decibel scale so quiet voices still move the waveform: -50 dBFS and below is 0, -10 dBFS is 1.
    /// </summary>
    public static double Of(ReadOnlySpan<byte> pcm16)
    {
        var samples = pcm16.Length / 2;
        if (samples == 0)
        {
            return 0;
        }

        double sum = 0;
        for (var i = 0; i < samples; i++)
        {
            var s = (short)(pcm16[2 * i] | (pcm16[(2 * i) + 1] << 8)) / 32768.0;
            sum += s * s;
        }

        var rms = Math.Sqrt(sum / samples);
        if (rms <= 0)
        {
            return 0;
        }

        var db = 20 * Math.Log10(rms);
        return Math.Clamp((db + 50) / 40, 0, 1);
    }
}
