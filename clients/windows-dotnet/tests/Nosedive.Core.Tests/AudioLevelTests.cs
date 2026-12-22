using Nosedive.Core.Audio;

namespace Nosedive.Core.Tests;

public sealed class AudioLevelTests
{
    private static byte[] Sine(double amplitude, int samples = 2400)
    {
        var bytes = new byte[samples * 2];
        for (var i = 0; i < samples; i++)
        {
            var s = (short)Math.Round(amplitude * 32767 * Math.Sin(2 * Math.PI * 220 * i / 24_000.0));
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), s);
        }

        return bytes;
    }

    [Fact]
    public void Silence_and_empty_audio_are_zero()
    {
        Assert.Equal(0, AudioLevel.Of([]));
        Assert.Equal(0, AudioLevel.Of(new byte[4800]));
        Assert.Equal(0, AudioLevel.Of([0x01])); // half a sample
    }

    [Fact]
    public void Louder_audio_is_higher_and_stays_between_zero_and_one()
    {
        var quiet = AudioLevel.Of(Sine(0.01));
        var normal = AudioLevel.Of(Sine(0.1));
        var loud = AudioLevel.Of(Sine(0.9));
        Assert.InRange(quiet, 0, 0.4);
        Assert.True(normal > quiet);
        Assert.True(loud > normal);
        Assert.Equal(1, loud);
    }
}
