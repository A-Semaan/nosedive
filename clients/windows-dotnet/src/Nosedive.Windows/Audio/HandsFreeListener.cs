using NAudio.CoreAudioApi;
using NAudio.Wave;
using Nosedive.Core.Audio;

namespace Nosedive.Windows.Audio;

/// <summary>
/// Hands-free listening: keeps the default microphone open while connected and passes only
/// stretches of speech (found by <see cref="VoiceActivityDetector"/>) to the brain, which
/// transcribes them on this PC and acts only on "&lt;wake phrase&gt;, …" or a follow-up. Silence
/// and room noise never leave this class.
/// </summary>
internal sealed class HandsFreeListener : IDisposable
{
#pragma warning disable CS0618 // WasapiCapture is marked obsolete in NAudio 3 but still supported.
    private WasapiCapture? _capture;
#pragma warning restore CS0618
    private PcmConverter? _converter;
    private readonly VoiceActivityDetector _vad = new();
    private readonly object _gate = new();
    private bool _paused;

    public bool Running => _capture is not null;

    /// <summary>Speech began; the bytes are its lead-in and first frames.</summary>
    public event Action<byte[]>? SpeechStarted;

    public event Action<byte[]>? Chunk;

    public event Action? SpeechEnded;

    public event Action<string>? Failed;

    public void Start()
    {
        if (_capture is not null)
        {
            return;
        }

        try
        {
            var device = new MMDeviceEnumerator().GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
#pragma warning disable CS0618
            var capture = new WasapiCapture(device, useEventSync: true, audioBufferMillisecondsLength: 100);
#pragma warning restore CS0618
            var format = capture.WaveFormat;
            _converter = new PcmConverter(format.SampleRate, format.Channels);
            capture.DataAvailable += (_, e) => OnData(format, e.Buffer.AsSpan(0, e.BytesRecorded));
            capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception is { } ex)
                {
                    Failed?.Invoke("The microphone stopped: " + ex.Message);
                }
            };
            capture.StartRecording();
            _capture = capture;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            Failed?.Invoke("No microphone is available for hands-free listening: " + e.Message);
        }
    }

    /// <summary>Push-to-talk is held (or listening is muted): drop what is heard until resumed.</summary>
    public void Pause()
    {
        lock (_gate)
        {
            var wasSpeaking = _vad.InSpeech;
            _paused = true;
            _vad.Reset();
            if (wasSpeaking)
            {
                SpeechEnded?.Invoke();
            }
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            _vad.Reset();
            _paused = false;
        }
    }

    public void Stop()
    {
        var capture = _capture;
        _capture = null;
        if (capture is null)
        {
            return;
        }

        Pause();
        capture.StopRecording();
        capture.Dispose();
        _converter = null;
        Resume();
    }

    public void Dispose() => Stop();

    private void OnData(WaveFormat format, ReadOnlySpan<byte> data)
    {
        var converter = _converter;
        if (converter is null || data.IsEmpty)
        {
            return;
        }

        byte[] pcm;
        if (format.Encoding == WaveFormatEncoding.IeeeFloat || (format is WaveFormatExtensible && format.BitsPerSample == 32))
        {
            pcm = converter.Convert(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(data));
        }
        else if (format.BitsPerSample == 16)
        {
            pcm = converter.ConvertPcm16(data);
        }
        else
        {
            return;
        }

        lock (_gate)
        {
            if (_paused || pcm.Length == 0)
            {
                return;
            }

            foreach (var (ev, audio) in _vad.Feed(pcm))
            {
                switch (ev)
                {
                    case VoiceEvent.Started:
                        SpeechStarted?.Invoke(audio);
                        break;
                    case VoiceEvent.Continued:
                        Chunk?.Invoke(audio);
                        break;
                    case VoiceEvent.Ended:
                        SpeechEnded?.Invoke();
                        break;
                }
            }
        }
    }
}
