using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ManagedWebEngine.Media.MediaFoundation;

/// <summary>
/// The Direct3D 11 side of frame-server mode: a device (hardware, else WARP) shared with the media engine through a DXGI device
/// manager, so decoding runs on the GPU where there is one; the engine transfers each frame into a BGRA render target texture,
/// which is copied to a staging texture and read back into a BGRA buffer for the element's external surface. Used by one
/// player's frame thread only. The few Direct3D methods are called through their vtable slots (d3d11.h order) instead of
/// wrappers declaring the 100-odd methods before them.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class VideoFrameReader : IDisposable
{
    private const int DriverTypeHardware = 1;
    private const int DriverTypeWarp = 5;
    private const uint CreateDeviceBgraSupport = 0x20;
    private const uint CreateDeviceVideoSupport = 0x800;
    private const uint SdkVersion = 7;
    private const uint UsageDefault = 0;
    private const uint UsageStaging = 3;
    private const uint BindShaderResource = 0x8;
    private const uint BindRenderTarget = 0x20;
    private const uint CpuAccessRead = 0x20000;
    private const int MapRead = 1;

    private static readonly Guid Multithread = new("9b7e4e00-342c-4106-a19f-4f2704f689f0");

    private readonly nint _device;
    private readonly nint _context;
    private nint _target;
    private nint _staging;
    private int _width;
    private int _height;
    private byte[] _pixels = [];

    private VideoFrameReader(nint device, nint context, nint manager)
    {
        _device = device;
        _context = context;
        DeviceManager = manager;
    }

    /// <summary>The IMFDXGIDeviceManager to set as MF_MEDIA_ENGINE_DXGI_MANAGER.</summary>
    public nint DeviceManager { get; }

    /// <summary>A reader on a hardware device with video support, else on WARP (software rendering, software decoding).</summary>
    public static VideoFrameReader Create()
    {
        nint device = 0, context = 0;
        var hresult = 0;
        foreach (var (driver, flags) in new[]
        {
            (DriverTypeHardware, CreateDeviceBgraSupport | CreateDeviceVideoSupport),
            (DriverTypeWarp, CreateDeviceBgraSupport | CreateDeviceVideoSupport),
            (DriverTypeWarp, CreateDeviceBgraSupport),
        })
        {
            hresult = D3D11CreateDevice(0, driver, 0, flags, 0, 0, SdkVersion, out device, out _, out context);
            if (hresult >= 0)
            {
                break;
            }
        }

        MF.Check(hresult, "D3D11CreateDevice");
        try
        {
            // The media engine uses the device from its own threads.
            MF.Check(Marshal.QueryInterface(device, in Multithread, out var multithread), "ID3D10Multithread");
            ((delegate* unmanaged<nint, int, int>)(*(void***)multithread)[5])(multithread, 1); // SetMultithreadProtected
            Marshal.Release(multithread);

            MF.Check(MF.MFCreateDXGIDeviceManager(out var token, out var manager), "MFCreateDXGIDeviceManager");
            var reset = ((delegate* unmanaged<nint, nint, uint, int>)(*(void***)manager)[7])(manager, device, token); // ResetDevice
            if (reset < 0)
            {
                Marshal.Release(manager);
                MF.Check(reset, "IMFDXGIDeviceManager.ResetDevice");
            }

            return new VideoFrameReader(device, context, manager);
        }
        catch
        {
            Marshal.Release(context);
            Marshal.Release(device);
            throw;
        }
    }

    /// <summary>
    /// The current frame of <paramref name="engine"/> at <paramref name="width"/> by <paramref name="height"/>: tightly packed
    /// BGRA rows (stride width * 4) in a buffer this reader reuses for the next frame.
    /// </summary>
    public ReadOnlyMemory<byte> Read(IMFMediaEngine engine, int width, int height)
    {
        EnsureTextures(width, height);
        var destination = new Rect { Right = width, Bottom = height };
        var border = new Argb { Alpha = 255 };
        engine.TransferVideoFrame(_target, null, &destination, &border);

        ((delegate* unmanaged<nint, nint, nint, void>)(*(void***)_context)[47])(_context, _staging, _target); // CopyResource
        MappedSubresource mapped;
        MF.Check(((delegate* unmanaged<nint, nint, uint, int, uint, MappedSubresource*, int>)(*(void***)_context)[14])(
            _context, _staging, 0, MapRead, 0, &mapped), "ID3D11DeviceContext.Map"); // Map
        try
        {
            var row = width * 4;
            for (var y = 0; y < height; y++)
            {
                new ReadOnlySpan<byte>((byte*)mapped.Data + (long)y * mapped.RowPitch, row).CopyTo(_pixels.AsSpan(y * row, row));
            }
        }
        finally
        {
            ((delegate* unmanaged<nint, nint, uint, void>)(*(void***)_context)[15])(_context, _staging, 0); // Unmap
        }

        return _pixels;
    }

    public void Dispose()
    {
        ReleaseTextures();
        Marshal.Release(DeviceManager);
        Marshal.Release(_context);
        Marshal.Release(_device);
    }

    private void EnsureTextures(int width, int height)
    {
        if (width == _width && height == _height && _target != 0)
        {
            return;
        }

        ReleaseTextures();
        var description = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = MF.DxgiFormatB8G8R8A8Unorm,
            SampleCount = 1,
            Usage = UsageDefault,
            BindFlags = BindRenderTarget | BindShaderResource,
        };
        _target = CreateTexture(description);
        description.Usage = UsageStaging;
        description.BindFlags = 0;
        description.CpuAccessFlags = CpuAccessRead;
        _staging = CreateTexture(description);
        _width = width;
        _height = height;
        _pixels = new byte[width * height * 4];
    }

    private nint CreateTexture(Texture2DDescription description)
    {
        nint texture;
        MF.Check(((delegate* unmanaged<nint, Texture2DDescription*, nint, nint*, int>)(*(void***)_device)[5])(
            _device, &description, 0, &texture), "ID3D11Device.CreateTexture2D"); // CreateTexture2D
        return texture;
    }

    private void ReleaseTextures()
    {
        if (_target != 0)
        {
            Marshal.Release(_target);
            _target = 0;
        }

        if (_staging != 0)
        {
            Marshal.Release(_staging);
            _staging = 0;
        }
    }

    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags, nint featureLevels,
        uint featureLevelCount, uint sdkVersion, out nint device, out int featureLevel, out nint context);

    [StructLayout(LayoutKind.Sequential)]
    private struct Texture2DDescription
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MappedSubresource
    {
        public nint Data;
        public uint RowPitch, DepthPitch;
    }
}
