using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;

namespace ManagedWebEngine.Gpu.WebGpu;

/// <summary>
/// Native memory for the duration of one call: UTF-8 strings and arrays of structs that a descriptor points to. Freed together
/// when the call returns.
/// </summary>
internal sealed unsafe class Arena : IDisposable
{
    private readonly List<nint> _blocks = [];

    public byte* Utf8(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var pointer = SilkMarshal.StringToPtr(text, NativeStringEncoding.UTF8);
        _blocks.Add(pointer);
        return (byte*)pointer;
    }

    public T* Array<T>(int count) where T : unmanaged
    {
        if (count == 0)
        {
            return null;
        }

        var size = (nuint)(sizeof(T) * count);
        var pointer = NativeMemory.AllocZeroed(size);
        _blocks.Add((nint)pointer);
        return (T*)pointer;
    }

    public T* One<T>(T value) where T : unmanaged
    {
        var pointer = Array<T>(1);
        *pointer = value;
        return pointer;
    }

    public void Dispose()
    {
        foreach (var block in _blocks)
        {
            // Strings come from SilkMarshal, structs from NativeMemory; SilkMarshal.Free frees what it allocated and only that.
            if (!SilkMarshal.Free(block))
            {
                NativeMemory.Free((void*)block);
            }
        }

        _blocks.Clear();
    }
}

/// <summary>The WebGPU IDL strings of the contract mapped to webgpu.h's enumerations.</summary>
internal static class Names
{
    /// <summary>"triangle-list" to TriangleList, "rgba8unorm" to Rgba8Unorm: the IDL string without hyphens, ignoring case.</summary>
    public static T Parse<T>(string value) where T : struct, Enum
    {
        if (Enum.TryParse<T>(value.Replace("-", "", StringComparison.Ordinal), ignoreCase: true, out var parsed)
            && !value.Contains("force32", StringComparison.OrdinalIgnoreCase))
        {
            return parsed;
        }

        throw new ArgumentException($"'{value}' is not a valid value for {typeof(T).Name}.");
    }

    public static TextureFormat Format(string value) => Parse<TextureFormat>(value);

    public static TextureDimension TextureDimension(string value) => value switch
    {
        "1d" => Silk.NET.WebGPU.TextureDimension.Dimension1D,
        "2d" => Silk.NET.WebGPU.TextureDimension.Dimension2D,
        "3d" => Silk.NET.WebGPU.TextureDimension.Dimension3D,
        _ => throw new ArgumentException($"'{value}' is not a valid value for GPUTextureDimension."),
    };

    public static TextureViewDimension ViewDimension(string? value) => value switch
    {
        null => TextureViewDimension.DimensionUndefined,
        "1d" => TextureViewDimension.Dimension1D,
        "2d" => TextureViewDimension.Dimension2D,
        "2d-array" => TextureViewDimension.Dimension2DArray,
        "cube" => TextureViewDimension.DimensionCube,
        "cube-array" => TextureViewDimension.DimensionCubeArray,
        "3d" => TextureViewDimension.Dimension3D,
        _ => throw new ArgumentException($"'{value}' is not a valid value for GPUTextureViewDimension."),
    };

    public static string ErrorType(ErrorType type) => type switch
    {
        Silk.NET.WebGPU.ErrorType.OutOfMemory => "out-of-memory",
        Silk.NET.WebGPU.ErrorType.Validation => "validation",
        _ => "internal",
    };

    public static unsafe string Text(byte* text) => text is null ? "" : Marshal.PtrToStringUTF8((nint)text) ?? "";
}
