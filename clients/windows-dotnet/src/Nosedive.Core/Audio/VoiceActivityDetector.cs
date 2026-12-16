namespace Nosedive.Core.Audio;

/// <summary>What <see cref="VoiceActivityDetector.Feed"/> found in a chunk.</summary>
public enum VoiceEvent
{
    /// <summary>Speech began: <c>Audio</c> holds the lead-in (the moment before it) and the speech so far.</summary>
    Started,

    /// <summary>More speech (or a short pause inside it).</summary>
    Continued,

    /// <summary>The speaker stopped: send the end of the utterance.</summary>
    Ended,
}

/// <summary>
/// Hands-free listening: finds stretches of speech in the open microphone (PCM16, 24 kHz mono)
/// so that only those go to the brain for local transcription. Energy-based, with a noise floor
/// that follows the room: a frame is voiced when it is well above the floor; speech starts after a
/// few voiced frames in a row and ends after a pause, or at the length cap.
/// </summary>
public sealed class VoiceActivityDetector
{
    public const int Rate = PcmConverter.TargetRate;
    private const int FrameSamples = Rate / 50; // 20 ms
    private const int FrameBytes = FrameSamples * 2;

    private readonly int _startFrames;
    private readonly int _endFrames;
    private readonly int _leadInFrames;
    private readonly int _maxFrames;
    private readonly double _minDbfs;
    private readonly double _aboveFloorDb;
    private readonly Queue<byte[]> _leadIn = new();
    private readonly List<byte[]> _pending = new();
    private byte[] _carry = [];
    private double _floorDbfs = -60;
    private int _voicedRun;
    private int _silentRun;
    private int _speechFrames;

    public VoiceActivityDetector(
        TimeSpan? startAfter = null, TimeSpan? endAfter = null, TimeSpan? leadIn = null, TimeSpan? maxLength = null,
        double minDbfs = -42, double aboveFloorDb = 12)
    {
        _startFrames = Frames(startAfter ?? TimeSpan.FromMilliseconds(120));
        _endFrames = Frames(endAfter ?? TimeSpan.FromMilliseconds(700)); // answer sooner; "Jarvis … task" split in two still works
        _leadInFrames = Frames(leadIn ?? TimeSpan.FromMilliseconds(400));
        _maxFrames = Frames(maxLength ?? TimeSpan.FromSeconds(15)); // a request is short; noise never holds the queue long
        _minDbfs = minDbfs;
        _aboveFloorDb = aboveFloorDb;
    }

    public bool InSpeech { get; private set; }

    /// <summary>Feeds microphone audio; returns what happened, each with the audio to send for it.</summary>
    public IReadOnlyList<(VoiceEvent Event, byte[] Audio)> Feed(ReadOnlySpan<byte> pcm16)
    {
        var events = new List<(VoiceEvent, byte[])>();
        var data = new byte[_carry.Length + pcm16.Length];
        _carry.CopyTo(data, 0);
        pcm16.CopyTo(data.AsSpan(_carry.Length));
        var offset = 0;
        while (data.Length - offset >= FrameBytes)
        {
            var frame = data.AsSpan(offset, FrameBytes).ToArray();
            offset += FrameBytes;
            Step(frame, events);
        }

        _carry = data[offset..];
        return events;
    }

    /// <summary>Forget any speech in progress (push-to-talk took over, or listening was muted).</summary>
    public void Reset()
    {
        InSpeech = false;
        _voicedRun = _silentRun = _speechFrames = 0;
        _leadIn.Clear();
        _pending.Clear();
        _carry = [];
    }

    private void Step(byte[] frame, List<(VoiceEvent, byte[])> events)
    {
        var db = Dbfs(frame);
        var voiced = db > Math.Max(_minDbfs, _floorDbfs + _aboveFloorDb);
        if (!InSpeech)
        {
            // The floor follows quiet frames quickly and loud ones slowly (so speech doesn't raise it much).
            _floorDbfs += (db - _floorDbfs) * (db < _floorDbfs ? 0.2 : 0.01);
            if (voiced)
            {
                _voicedRun++;
                _pending.Add(frame);
                if (_voicedRun >= _startFrames)
                {
                    InSpeech = true;
                    _silentRun = 0;
                    _speechFrames = _pending.Count;
                    events.Add((VoiceEvent.Started, Concat(_leadIn.Concat(_pending))));
                    _leadIn.Clear();
                    _pending.Clear();
                }

                return;
            }

            // A blip too short to be speech goes back into the lead-in.
            foreach (var p in _pending)
            {
                PushLeadIn(p);
            }

            _pending.Clear();
            _voicedRun = 0;
            PushLeadIn(frame);
            return;
        }

        _speechFrames++;
        _silentRun = voiced ? 0 : _silentRun + 1;
        events.Add((VoiceEvent.Continued, frame));
        if (_silentRun >= _endFrames || _speechFrames >= _maxFrames)
        {
            events.Add((VoiceEvent.Ended, []));
            InSpeech = false;
            _voicedRun = 0;
            _silentRun = 0;
            _speechFrames = 0;
        }
    }

    private void PushLeadIn(byte[] frame)
    {
        _leadIn.Enqueue(frame);
        while (_leadIn.Count > _leadInFrames)
        {
            _leadIn.Dequeue();
        }
    }

    private static byte[] Concat(IEnumerable<byte[]> frames) => frames.SelectMany(f => f).ToArray();

    private static int Frames(TimeSpan t) => Math.Max(1, (int)Math.Round(t.TotalMilliseconds / 20));

    public static double Dbfs(ReadOnlySpan<byte> pcm16)
    {
        double sum = 0;
        var n = pcm16.Length / 2;
        if (n == 0)
        {
            return -120;
        }

        for (var i = 0; i < n; i++)
        {
            double s = BitConverter.ToInt16(pcm16.Slice(i * 2, 2)) / 32768.0;
            sum += s * s;
        }

        var rms = Math.Sqrt(sum / n);
        return rms <= 1e-6 ? -120 : 20 * Math.Log10(rms);
    }
}
