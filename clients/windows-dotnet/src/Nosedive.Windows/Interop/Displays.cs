using System.Runtime.InteropServices;
using global::Windows.Win32;
using global::Windows.Win32.Foundation;
using global::Windows.Win32.Graphics.Gdi;
using global::Windows.Win32.UI.HiDpi;
using Nosedive.Core.Geometry;

namespace Nosedive.Windows.Interop;

/// <summary>The monitor layout in physical pixels (the process is Per-Monitor-V2 aware).</summary>
internal static unsafe class Displays
{
    public sealed record Monitor(nint Handle, PhysicalRect Bounds, double DpiScale, bool IsPrimary, string DeviceName);

    public static IReadOnlyList<Monitor> Enumerate()
    {
        var list = new List<Monitor>();
        var handle = GCHandle.Alloc(list);
        try
        {
            PInvoke.EnumDisplayMonitors(HDC.Null, (RECT*)null, &Callback, (LPARAM)GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return list;
    }

    public static DisplayLayout Layout()
    {
        var monitors = Enumerate();
        return DisplayLayout.Create(monitors.Select(m => (m.Bounds, m.DpiScale, m.IsPrimary, (string?)m.DeviceName)));
    }

    /// <summary>The native monitor handle for a protocol display id in the current layout.</summary>
    public static Monitor? ForDisplay(DisplayLayout layout, uint id)
    {
        var d = layout.ById(id);
        return d is null ? null : Enumerate().FirstOrDefault(m => m.DeviceName == d.DeviceName);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static BOOL Callback(HMONITOR monitor, HDC hdc, RECT* rect, LPARAM data)
    {
        var list = (List<Monitor>)GCHandle.FromIntPtr(data).Target!;
        var info = new MONITORINFOEXW();
        info.monitorInfo.cbSize = (uint)sizeof(MONITORINFOEXW);
        if (PInvoke.GetMonitorInfo(monitor, (MONITORINFO*)&info))
        {
            var r = info.monitorInfo.rcMonitor;
            var scale = 1.0;
            if (PInvoke.GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpiX, out _).Succeeded)
            {
                scale = dpiX / 96.0;
            }

            var primary = (info.monitorInfo.dwFlags & 1) != 0; // MONITORINFOF_PRIMARY
            list.Add(new Monitor((nint)monitor.Value, new PhysicalRect(r.left, r.top, r.right - r.left, r.bottom - r.top), scale, primary, info.szDevice.ToString()));
        }

        return true;
    }
}
