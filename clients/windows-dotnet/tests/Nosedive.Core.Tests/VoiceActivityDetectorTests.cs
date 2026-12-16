using Nosedive.Core.Audio;

namespace Nosedive.Core.Tests;

public sealed class VoiceActivityDetectorTests
{
    private const int Rate = 24_000;

    private static byte[] Tone(int ms, double amplitude, int hz = 220)
    {
        var n = Rate * ms / 1000;
        var bytes = new byte[n * 2];
        var rng = new Random(7);
        for (var i = 0; i < n; i++)
        {
            var s = (short)Math.Clamp((amplitude * Math.Sin(2 * Math.PI * hz * i / Rate) + (rng.NextDouble() - 0.5) * 20) , short.MinValue, short.MaxValue);
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), s);
        }

        return bytes;
    }

    private static List<(VoiceEvent Event, byte[] Audio)> FeedInChunks(VoiceActivityDetector vad, params byte[][] parts)
    {
        var all = parts.SelectMany(p => p).ToArray();
        var events = new List<(VoiceEvent, byte[])>();
        for (var i = 0; i < all.Length; i += 2400)
        {
            events.AddRange(vad.Feed(all.AsSpan(i, Math.Min(2400, all.Length - i))));
        }

        return events;
    }

    [Fact]
    public void Silence_and_room_noise_never_start_speech()
    {
        var vad = new VoiceActivityDetector();
        Assert.Empty(FeedInChunks(vad, Tone(3000, 30)));
        Assert.False(vad.InSpeech);
    }

    [Fact]
    public void Speech_starts_with_its_lead_in_and_ends_after_a_pause()
    {
        var vad = new VoiceActivityDetector();
        var events = FeedInChunks(vad, Tone(1000, 30), Tone(1200, 8000), Tone(1500, 30));
        Assert.Equal(VoiceEvent.Started, events[0].Event);
        Assert.True(events[0].Audio.Length >= Rate * 2 * 300 / 1000, "the moment before speech is kept");
        Assert.Single(events, e => e.Event == VoiceEvent.Ended);
        Assert.Equal(VoiceEvent.Ended, events[^1].Event);
        Assert.False(vad.InSpeech);
    }

    [Fact]
    public void A_short_click_is_not_speech()
    {
        var vad = new VoiceActivityDetector();
        Assert.Empty(FeedInChunks(vad, Tone(500, 30), Tone(40, 9000), Tone(500, 30)));
    }

    [Fact]
    public void A_pause_inside_a_sentence_does_not_end_it()
    {
        var vad = new VoiceActivityDetector();
        var events = FeedInChunks(vad, Tone(500, 30), Tone(800, 8000), Tone(400, 30), Tone(800, 8000), Tone(1500, 30));
        Assert.Single(events, e => e.Event == VoiceEvent.Started);
        Assert.Single(events, e => e.Event == VoiceEvent.Ended);
    }

    [Fact]
    public void Endless_speech_is_cut_at_the_length_cap()
    {
        var vad = new VoiceActivityDetector(maxLength: TimeSpan.FromSeconds(2));
        var events = FeedInChunks(vad, Tone(300, 30), Tone(5000, 8000));
        Assert.Contains(events, e => e.Event == VoiceEvent.Ended);
    }
}
