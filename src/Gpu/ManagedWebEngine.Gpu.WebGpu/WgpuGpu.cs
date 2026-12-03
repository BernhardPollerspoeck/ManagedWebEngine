using System.Runtime.InteropServices;
using Silk.NET.Core.Contexts;
using Silk.NET.WebGPU;
using Silk.NET.WebGPU.Extensions.WGPU;

namespace ManagedWebEngine.Gpu.WebGpu;

/// <summary>
/// <see cref="IGpu"/> on wgpu-native (through Silk.NET.WebGPU): one wgpu instance per object, on Vulkan, or GL as fallback.
/// Without a usable driver <see cref="RequestAdapter"/> returns null. Asynchronous calls of webgpu.h wait by polling the device.
/// </summary>
public sealed unsafe class WgpuGpu : IGpu, IDisposable
{
    private readonly bool _disabled;
    private WebGPU? _api;
    private Wgpu? _wgpu;
    private Instance* _instance;

    /// <summary>
    /// <paramref name="disabled"/> makes every <see cref="RequestAdapter"/> return null, as on a machine without a usable GPU
    /// driver (for tests and hosts that switch WebGPU off).
    /// </summary>
    public WgpuGpu(bool disabled = false)
    {
        _disabled = disabled;
    }

    public string PreferredCanvasFormat => "bgra8unorm";

    internal WebGPU Api => _api!;

    internal Wgpu Wgpu => _wgpu!;

    public IGpuAdapter? RequestAdapter(GpuRequestAdapterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (_disabled || !EnsureInstance())
        {
            return null;
        }

        var requestOptions = new RequestAdapterOptions
        {
            PowerPreference = options.PowerPreference switch
            {
                "low-power" => PowerPreference.LowPower,
                "high-performance" => PowerPreference.HighPerformance,
                _ => PowerPreference.Undefined,
            },
            ForceFallbackAdapter = options.ForceFallbackAdapter,
        };
        Adapter* adapter = null;
        // A callback made from a delegate stays registered (and rooted) until it is disposed.
        using var callback = new PfnRequestAdapterCallback((status, result, _, _) =>
        {
            if (status == RequestAdapterStatus.Success)
            {
                adapter = result;
            }
        });
        // wgpu-native answers requestAdapter before it returns.
        _api!.InstanceRequestAdapter(_instance, &requestOptions, callback, null);
        return adapter is null ? null : new WgpuAdapter(this, adapter);
    }

    public IGpuCanvasContext CreateCanvasContext(int width, int height) => new WgpuCanvasContext(width, height);

    public void Dispose()
    {
        if (_instance is not null)
        {
            _api!.InstanceRelease(_instance);
            _instance = null;
        }
    }

    private bool EnsureInstance()
    {
        if (_instance is not null)
        {
            return true;
        }

        try
        {
            _api ??= new WebGPU(new LibraryContext(LoadNative()));
            _wgpu ??= new Wgpu(_api.Context);
            var descriptor = new InstanceDescriptor();
            _instance = _api.CreateInstance(&descriptor);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or FileNotFoundException or BadImageFormatException)
        {
            // No wgpu-native for this platform: no adapter, as without a driver.
            return false;
        }

        return _instance is not null;
    }

    // wgpu-native through the runtime's own probing (the app folder and runtimes/<rid>/native of the deps file), which
    // Silk.NET's default loader does not search when the app runs from its build output.
    private static nint LoadNative()
    {
        var name = OperatingSystem.IsWindows() ? "wgpu_native" : "libwgpu_native";
        return NativeLibrary.Load(name, typeof(WgpuGpu).Assembly, DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories);
    }

    private sealed class LibraryContext(nint library) : INativeContext
    {
        public nint GetProcAddress(string proc, int? slot = null) => NativeLibrary.GetExport(library, proc);

        public bool TryGetProcAddress(string proc, out nint address, int? slot = null) => NativeLibrary.TryGetExport(library, proc, out address);

        public void Dispose()
        {
            // The library stays loaded for the process: other instances use it.
        }
    }
}

internal sealed unsafe class WgpuAdapter : IGpuAdapter
{
    private readonly WgpuGpu _gpu;
    private Adapter* _adapter;

    public WgpuAdapter(WgpuGpu gpu, Adapter* adapter)
    {
        _gpu = gpu;
        _adapter = adapter;
        AdapterProperties properties = default;
        gpu.Api.AdapterGetProperties(adapter, &properties);
        Info = new GpuAdapterInfo(Names.Text(properties.VendorName), Names.Text(properties.Architecture), Names.Text(properties.Name),
            Names.Text(properties.DriverDescription));
        IsFallbackAdapter = properties.AdapterType == AdapterType.Cpu;
        SupportedLimits limits = default;
        gpu.Api.AdapterGetLimits(adapter, &limits);
        Limits = WgpuDevice.ToDictionary(limits.Limits);
    }

    public GpuAdapterInfo Info { get; }

    public bool IsFallbackAdapter { get; }

    public IReadOnlyDictionary<string, double> Limits { get; }

    public IGpuDevice RequestDevice(string? label = null)
    {
        ObjectDisposedException.ThrowIf(_adapter is null, this);
        return WgpuDevice.Create(_gpu, _adapter, label);
    }

    public void Dispose()
    {
        if (_adapter is not null)
        {
            _gpu.Api.AdapterRelease(_adapter);
            _adapter = null;
        }
    }
}
