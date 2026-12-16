using System.Diagnostics;
using System.Runtime.InteropServices;
using global::Windows.Win32;
using global::Windows.Win32.Foundation;
using global::Windows.Win32.Graphics.Dwm;
using global::Windows.Win32.Security;
using global::Windows.Win32.System.Threading;
using global::Windows.Win32.UI.WindowsAndMessaging;
using Nosedive.Core.Geometry;
using Nosedive.Core.Session;

namespace Nosedive.Windows.Interop;

/// <summary>Top-level windows, process identity and elevation.</summary>
internal static unsafe class Win32Windows
{
    public sealed record WindowInfo(nint Handle, int ProcessId, string Title, PhysicalRect Bounds);

    /// <summary>Visible, uncloaked, non-minimized top-level windows in z-order (topmost first).</summary>
    public static IReadOnlyList<WindowInfo> TopLevel(int? processId = null)
    {
        var list = new List<WindowInfo>();
        var handle = GCHandle.Alloc(list);
        try
        {
            PInvoke.EnumWindows(&Callback, (LPARAM)GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return processId is null ? list : [.. list.Where(w => w.ProcessId == processId)];
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static BOOL Callback(HWND hwnd, LPARAM data)
    {
        var list = (List<WindowInfo>)GCHandle.FromIntPtr(data).Target!;
        if (!PInvoke.IsWindowVisible(hwnd) || PInvoke.IsIconic(hwnd))
        {
            return true;
        }

        int cloaked = 0;
        if (PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(int)).Succeeded && cloaked != 0)
        {
            return true;
        }

        if (Bounds(hwnd) is not { Width: > 0, Height: > 0 } bounds)
        {
            return true;
        }

        uint pid;
        _ = PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        list.Add(new WindowInfo((nint)hwnd.Value, (int)pid, Title(hwnd), bounds));
        return true;
    }

    /// <summary>The window's visible frame (DWM extended frame bounds, without the invisible resize border).</summary>
    public static PhysicalRect? Bounds(HWND hwnd)
    {
        RECT r;
        if (PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_EXTENDED_FRAME_BOUNDS, &r, (uint)sizeof(RECT)).Failed &&
            !PInvoke.GetWindowRect(hwnd, out r))
        {
            return null;
        }

        return new PhysicalRect(r.left, r.top, r.right - r.left, r.bottom - r.top);
    }

    public static string Title(HWND hwnd)
    {
        var len = PInvoke.GetWindowTextLength(hwnd);
        if (len <= 0)
        {
            return "";
        }

        var buffer = new char[len + 1];
        fixed (char* p = buffer)
        {
            var n = PInvoke.GetWindowText(hwnd, p, buffer.Length);
            return new string(p, 0, n);
        }
    }

    public static int ForegroundProcessId()
    {
        uint pid;
        _ = PInvoke.GetWindowThreadProcessId(PInvoke.GetForegroundWindow(), &pid);
        return (int)pid;
    }

    /// <summary>The process that owns the top-level window under a physical point.</summary>
    public static int ProcessAt(PhysicalPoint p)
    {
        var hwnd = PInvoke.WindowFromPoint(new System.Drawing.Point((int)p.X, (int)p.Y));
        var root = PInvoke.GetAncestor(hwnd, GET_ANCESTOR_FLAGS.GA_ROOT);
        uint pid;
        _ = PInvoke.GetWindowThreadProcessId(root, &pid);
        return (int)pid;
    }

    /// <summary>The process creation time (FILETIME ticks), so a reused pid never inherits a binding.</summary>
    public static long? StartTicks(int pid)
    {
        using var h = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h.IsInvalid)
        {
            return null;
        }

        return PInvoke.GetProcessTimes(h, out var created, out _, out _, out _)
            ? ((long)created.dwHighDateTime << 32) | (uint)created.dwLowDateTime
            : null;
    }

    /// <summary>
    /// Whether a process runs elevated (as administrator). Windows blocks input and hooks from a
    /// normal process into an elevated window (UIPI), so Nosedive can't control it and says so.
    /// A process we may not even query counts as elevated.
    /// </summary>
    public static bool IsElevated(int pid)
    {
        if (pid == 0 || pid == Environment.ProcessId)
        {
            return false;
        }

        using var process = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (process.IsInvalid)
        {
            return true;
        }

        if (!PInvoke.OpenProcessToken(process, TOKEN_ACCESS_MASK.TOKEN_QUERY, out var token))
        {
            return true; // access denied: a higher-integrity process
        }

        using (token)
        {
            TOKEN_ELEVATION elevation;
            return PInvoke.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenElevation, &elevation, (uint)sizeof(TOKEN_ELEVATION), out _)
                && elevation.TokenIsElevated != 0;
        }
    }

    public static bool SelfIsElevated() => Environment.IsPrivilegedProcess;

    /// <summary>Bind to the topmost visible window of a running app by process name (e.g. "notepad").</summary>
    public static TargetApp? FindApp(string processName)
    {
        var name = processName.Trim().ToLowerInvariant().Replace(".exe", "", StringComparison.Ordinal);
        var pids = Process.GetProcessesByName(name).Select(p => p.Id).ToHashSet();
        var window = TopLevel().FirstOrDefault(w => pids.Contains(w.ProcessId));
        if (window is null || StartTicks(window.ProcessId) is not { } start)
        {
            return null;
        }

        return new TargetApp(window.ProcessId, start, name, window.Handle);
    }
}
