using System.Diagnostics;
using System.Runtime.InteropServices;
using global::Windows.Win32;
using global::Windows.Win32.Foundation;
using global::Windows.Win32.UI.WindowsAndMessaging;
using Nosedive.Core.Safety;

namespace Nosedive.Windows.Safety;

/// <summary>
/// WH_KEYBOARD_LL and WH_MOUSE_LL on their own thread with a message loop. They only observe:
/// every event is passed on, nothing is swallowed. Each event goes to <see cref="Observed"/>
/// with its dwExtraInfo, so the agent's own tagged input is told apart from the user's.
/// Windows does not deliver input meant for an elevated window to these hooks (UIPI).
/// </summary>
internal sealed unsafe class LowLevelHooks : IDisposable
{
    private const uint VkEscape = 0x1B;
    private static LowLevelHooks? s_current;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private uint _threadId;
    private bool _failed;

    public LowLevelHooks()
    {
        s_current = this;
        _thread = new Thread(Run) { IsBackground = true, Name = "Nosedive input hooks", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    /// <summary>Raised on the hook thread. Handlers must be quick and never block.</summary>
    public event Action<UserInputEvent>? Observed;

    /// <summary>The hooks could not be installed or their loop died: the caller must treat this as a stop.</summary>
    public event Action<string>? Failed;

    public bool Installed { get; private set; }

    public void Dispose()
    {
        if (_threadId != 0)
        {
            PInvoke.PostThreadMessage(_threadId, PInvoke.WM_QUIT, default, default);
        }

        _thread.Join(TimeSpan.FromSeconds(2));
        _ready.Dispose();
    }

    private void Run()
    {
        _threadId = PInvoke.GetCurrentThreadId();
        var module = PInvoke.GetModuleHandle((string?)null);
        var keyboard = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, &KeyboardProc, module, 0);
        var mouse = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_MOUSE_LL, &MouseProc, module, 0);
        Installed = !keyboard.IsInvalid && !mouse.IsInvalid;
        _ready.Set();
        if (!Installed)
        {
            Failed?.Invoke("could not install the keyboard and mouse hooks");
            return;
        }

        try
        {
            while (true)
            {
                var r = PInvoke.GetMessage(out var msg, HWND.Null, 0, 0);
                if (r.Value == 0)
                {
                    break; // WM_QUIT
                }

                if (r.Value == -1)
                {
                    _failed = true;
                    break;
                }
            }
        }
        finally
        {
            keyboard.Dispose();
            mouse.Dispose();
            if (_failed)
            {
                Failed?.Invoke("the input hook loop failed");
            }
        }
    }

    private double Now => _clock.Elapsed.TotalSeconds;

    private void Raise(UserInputEvent e)
    {
        try
        {
            Observed?.Invoke(e);
        }
#pragma warning disable CA1031 // a handler bug must never break the user's input
        catch (Exception)
        {
        }
#pragma warning restore CA1031
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static LRESULT KeyboardProc(int code, WPARAM wParam, LPARAM lParam)
    {
        if (code >= 0 && s_current is { } self)
        {
            var info = (KBDLLHOOKSTRUCT*)lParam.Value;
            var msg = (uint)wParam.Value;
            var down = msg is PInvoke.WM_KEYDOWN or PInvoke.WM_SYSKEYDOWN;
            self.Raise(new UserInputEvent(down ? UserInputKind.KeyDown : UserInputKind.KeyUp, info->vkCode == VkEscape, (long)info->dwExtraInfo, self.Now));
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, code, wParam, lParam);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static LRESULT MouseProc(int code, WPARAM wParam, LPARAM lParam)
    {
        if (code >= 0 && s_current is { } self)
        {
            var info = (MSLLHOOKSTRUCT*)lParam.Value;
            UserInputKind? kind = (uint)wParam.Value switch
            {
                PInvoke.WM_MOUSEMOVE => UserInputKind.MouseMove,
                PInvoke.WM_LBUTTONDOWN or PInvoke.WM_RBUTTONDOWN or PInvoke.WM_MBUTTONDOWN or PInvoke.WM_XBUTTONDOWN => UserInputKind.MouseDown,
                PInvoke.WM_LBUTTONUP or PInvoke.WM_RBUTTONUP or PInvoke.WM_MBUTTONUP or PInvoke.WM_XBUTTONUP => UserInputKind.MouseUp,
                PInvoke.WM_MOUSEWHEEL or PInvoke.WM_MOUSEHWHEEL => UserInputKind.Scroll,
                _ => null,
            };
            if (kind is { } k)
            {
                self.Raise(new UserInputEvent(k, false, (long)info->dwExtraInfo, self.Now));
            }
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, code, wParam, lParam);
    }
}
