using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Nosedive.Windows.Capture;

/// <summary>
/// DXGI Desktop Duplication: the fallback for monitors when Windows.Graphics.Capture is
/// unavailable or fails. Monitors only (never used for a single app window: that fails closed).
/// </summary>
internal sealed class DxgiDuplicationCapturer
{
    public static (byte[] Bgra, int Width, int Height, int Stride)? CaptureMonitor(string deviceName, TimeSpan timeout)
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            using (adapter)
            {
                for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                {
                    using (output)
                    {
                        if (!string.Equals(output.Description.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        return Capture(adapter, output, timeout);
                    }
                }
            }
        }

        return null;
    }

    private static (byte[], int, int, int)? Capture(IDXGIAdapter1 adapter, IDXGIOutput output, TimeSpan timeout)
    {
        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, [], out ID3D11Device device, out ID3D11DeviceContext context).CheckError();
        using (device)
        using (context)
        using (var output1 = output.QueryInterface<IDXGIOutput1>())
        using (var duplication = output1.DuplicateOutput(device))
        {
            // The first acquired frame can be empty: try a few times within the timeout.
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                var result = duplication.AcquireNextFrame(200, out var info, out var resource);
                if (result.Failure)
                {
                    continue;
                }

                try
                {
                    if (info.LastPresentTime == 0 && info.AccumulatedFrames == 0)
                    {
                        continue;
                    }

                    using var texture = resource.QueryInterface<ID3D11Texture2D>();
                    var desc = texture.Description;
                    var staging = desc with { Usage = ResourceUsage.Staging, BindFlags = BindFlags.None, CPUAccessFlags = CpuAccessFlags.Read, MiscFlags = ResourceOptionFlags.None, MipLevels = 1, ArraySize = 1 };
                    using var copy = device.CreateTexture2D(staging);
                    context.CopyResource(copy, texture);
                    var map = context.Map(copy, 0, MapMode.Read);
                    try
                    {
                        var w = (int)desc.Width;
                        var h = (int)desc.Height;
                        var stride = w * 4;
                        var bytes = new byte[stride * h];
                        for (var row = 0; row < h; row++)
                        {
                            Marshal.Copy(map.DataPointer + (row * (int)map.RowPitch), bytes, row * stride, stride);
                        }

                        return (bytes, w, h, stride);
                    }
                    finally
                    {
                        context.Unmap(copy, 0);
                    }
                }
                finally
                {
                    resource.Dispose();
                    duplication.ReleaseFrame();
                }
            }
        }

        return null;
    }
}
