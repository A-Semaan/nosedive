using System.Runtime.InteropServices;
using global::Windows.Graphics.Capture;
using global::Windows.Graphics.DirectX;
using global::Windows.Graphics.DirectX.Direct3D11;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using WinRT;

namespace Nosedive.Windows.Capture;

/// <summary>
/// Windows.Graphics.Capture: one frame of a monitor or a window, read back from the GPU.
/// Windows draws its own yellow border around what is being captured while a session runs.
/// </summary>
internal sealed class WgcCapturer : IDisposable
{
    private static readonly Guid GraphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid Texture2DIid = typeof(ID3D11Texture2D).GUID;
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDirect3DDevice _winrtDevice;

    public WgcCapturer()
    {
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, [], out _device, out _context).CheckError();
        using var dxgi = _device.QueryInterface<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var inspectable));
        _winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
        Marshal.Release(inspectable);
    }

    public static bool IsSupported => GraphicsCaptureSession.IsSupported();

    public (byte[] Bgra, int Width, int Height, int Stride)? CaptureMonitor(nint hmonitor, TimeSpan timeout) =>
        Capture(CreateItem(i => i.CreateForMonitor(hmonitor, GraphicsCaptureItemIid)), timeout);

    public (byte[] Bgra, int Width, int Height, int Stride)? CaptureWindow(nint hwnd, TimeSpan timeout) =>
        Capture(CreateItem(i => i.CreateForWindow(hwnd, GraphicsCaptureItemIid)), timeout);

    public void Dispose()
    {
        _context.Dispose();
        _device.Dispose();
    }

    private (byte[] Bgra, int Width, int Height, int Stride)? Capture(GraphicsCaptureItem item, TimeSpan timeout)
    {
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, item.Size);
        using var session = pool.CreateCaptureSession(item);
        try
        {
            session.IsCursorCaptureEnabled = false;
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            // Older Windows 10 builds lack the property.
        }

        using var arrived = new ManualResetEventSlim();
        Direct3D11CaptureFrame? frame = null;
        pool.FrameArrived += (p, _) =>
        {
            frame ??= p.TryGetNextFrame();
            arrived.Set();
        };
        session.StartCapture();
        if (!arrived.Wait(timeout) || frame is null)
        {
            return null;
        }

        using (frame)
        {
            var access = frame.Surface.As<IDirect3DDxgiInterfaceAccess>();
            var iid = Texture2DIid;
            var ptr = access.GetInterface(ref iid);
            using var texture = new ID3D11Texture2D(ptr);
            return ReadBack(texture);
        }
    }

    private (byte[] Bgra, int Width, int Height, int Stride) ReadBack(ID3D11Texture2D texture)
    {
        var desc = texture.Description;
        var staging = desc with
        {
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
            MipLevels = 1,
            ArraySize = 1,
        };
        using var copy = _device.CreateTexture2D(staging);
        _context.CopyResource(copy, texture);
        var map = _context.Map(copy, 0, MapMode.Read);
        try
        {
            var width = (int)desc.Width;
            var height = (int)desc.Height;
            var stride = width * 4;
            var bytes = new byte[stride * height];
            for (var row = 0; row < height; row++)
            {
                Marshal.Copy(map.DataPointer + (row * (int)map.RowPitch), bytes, row * stride, stride);
            }

            return (bytes, width, height, stride);
        }
        finally
        {
            _context.Unmap(copy, 0);
        }
    }

    private static GraphicsCaptureItem CreateItem(Func<IGraphicsCaptureItemInterop, nint> create)
    {
        var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        var interop = factory.AsInterface<IGraphicsCaptureItemInterop>();
        var ptr = create(interop);
        try
        {
            return MarshalInterface<GraphicsCaptureItem>.FromAbi(ptr);
        }
        finally
        {
            Marshal.Release(ptr);
        }
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow([In] nint window, [In] in Guid iid);

        nint CreateForMonitor([In] nint monitor, [In] in Guid iid);
    }

    [ComImport]
    [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDirect3DDxgiInterfaceAccess
    {
        nint GetInterface([In] ref Guid iid);
    }
}
