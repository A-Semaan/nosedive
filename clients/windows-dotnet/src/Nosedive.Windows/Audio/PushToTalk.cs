using System.Windows.Interop;
using global::Windows.Win32;
using global::Windows.Win32.Foundation;
using global::Windows.Win32.UI.Input.KeyboardAndMouse;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Nosedive.Core.Audio;

namespace Nosedive.Windows.Audio;

/// <summary>
/// Push-to-talk: a global hotkey (RegisterHotKey) starts recording from the default microphone
/// (WASAPI shared mode via NAudio); releasing the key stops it. RegisterHotKey only reports the
/// press, so while recording the key is polled with GetAsyncKeyState. Audio is converted to the
/// protocol's PCM16 24 kHz mono and handed to <see cref="Chunk"/> in about 100 ms pieces.
/// </summary>
internal sealed class PushToTalk : IDisposable
{
    private const int HotkeyId = 0x4E44; // "ND"
    private readonly HwndSource _window;
    private readonly uint _key;
    private readonly System.Windows.Threading.DispatcherTimer _releasePoll;
#pragma warning disable CS0618 // WasapiCapture is marked obsolete in NAudio 3 but still supported; WasapiRecorder is a later migration.
    private WasapiCapture? _capture;
#pragma warning restore CS0618
    private PcmConverter? _converter;

    public PushToTalk(uint modifiers, uint key)
    {
        _key = key;
        _modifiers = modifiers;
        _window = new HwndSource(new HwndSourceParameters("Nosedive push-to-talk") { Width = 0, Height = 0, WindowStyle = 0 });
        _window.AddHook(WndProc);
        Registered = PInvoke.RegisterHotKey(new HWND(_window.Handle), HotkeyId, (HOT_KEY_MODIFIERS)(modifiers | 0x4000 /* MOD_NOREPEAT */), key);
        _releasePoll = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _releasePoll.Tick += (_, _) =>
        {
            if ((PInvoke.GetAsyncKeyState((int)_key) & 0x8000) == 0)
            {
                Stop();
            }
        };
    }

    public bool Registered { get; }

    public uint Modifiers => _modifiers;

    public uint Key => _key;

    private readonly uint _modifiers;

    /// <summary>Whether another app already holds these keys: registers them for a moment and lets go.</summary>
    public static bool IsFree(uint modifiers, uint key)
    {
        const int probeId = 0x4E45;
        if (!PInvoke.RegisterHotKey(HWND.Null, probeId, (HOT_KEY_MODIFIERS)(modifiers | 0x4000), key))
        {
            return false;
        }

        PInvoke.UnregisterHotKey(HWND.Null, probeId);
        return true;
    }

    public bool Recording => _capture is not null;

    public event Action<byte[]>? Chunk;

    public event Action? Started;

    public event Action? Ended;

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
#pragma warning disable CS0618 // see _capture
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
            _releasePoll.Start();
            Started?.Invoke();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            Failed?.Invoke("No microphone is available: " + e.Message);
        }
    }

    public void Stop()
    {
        _releasePoll.Stop();
        var capture = _capture;
        _capture = null;
        if (capture is null)
        {
            return;
        }

        capture.StopRecording();
        capture.Dispose();
        _converter = null;
        Ended?.Invoke();
    }

    public void Dispose()
    {
        Stop();
        if (Registered)
        {
            PInvoke.UnregisterHotKey(new HWND(_window.Handle), HotkeyId);
        }

        _window.Dispose();
    }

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

        if (pcm.Length > 0)
        {
            Chunk?.Invoke(pcm);
        }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == (int)PInvoke.WM_HOTKEY && wParam == HotkeyId)
        {
            Start();
            handled = true;
        }

        return 0;
    }
}
