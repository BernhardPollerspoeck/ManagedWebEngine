using System.Runtime.InteropServices;

namespace ManagedWebEngine.Images.Skia.Avif;

/// <summary>A decoded AV1 frame: its planes as samples (8 to 12 bits), the layout and the colour signalling of the stream.</summary>
internal sealed class YuvPicture
{
    public required int Width { get; init; }

    public required int Height { get; init; }

    /// <summary>0: 4:0:0 (monochrome), 1: 4:2:0, 2: 4:2:2, 3: 4:4:4 (dav1d's Dav1dPixelLayout).</summary>
    public required int Layout { get; init; }

    public required int BitDepth { get; init; }

    /// <summary>Y, U and V; U and V are empty for 4:0:0. Each plane is row-major with its own width.</summary>
    public required ushort[][] Planes { get; init; }

    public required int ChromaWidth { get; init; }

    /// <summary>The matrix coefficients of the sequence header (CICP), used when the item has no nclx colr.</summary>
    public required int Matrix { get; init; }

    public required bool FullRange { get; init; }
}

/// <summary>
/// dav1d (BSD-2-Clause, VideoLAN), the AV1 decoder, through own P/Invoke of its C API (API 7, dav1d 1.5). It decodes on the
/// calling thread (one thread, frame delay 1): no worker threads, so it runs in the renderer's sandbox like the rest of the
/// engine. Only the fields of the C structs the decoder needs are read, at their offsets on 64-bit Linux and Windows.
/// </summary>
internal static unsafe partial class Dav1d
{
    private const string Library = "dav1d";

    // DAV1D_ERR(EAGAIN): EAGAIN is 11 on Linux and on Windows.
    private const int Again = -11;

    // Dav1dSettings: n_threads, max_frame_delay, apply_grain, operating_point, all_layers, frame_size_limit (all 32 bit).
    private const int SettingsThreads = 0;
    private const int SettingsFrameDelay = 4;
    private const int SettingsAllLayers = 16;
    private const int SettingsFrameSizeLimit = 20;

    // Dav1dPicture: seq_hdr, frame_hdr, data[3], stride[2], then Dav1dPictureParameters p { w, h, layout, bpc }.
    private const int PictureData = 16;
    private const int PictureStride = 40;
    private const int PictureParameters = 56;

    // Dav1dSequenceHeader: uint8_t profile, int max_width, max_height, layout, pri, trc, mtrx, chr, uint8_t hbd, color_range.
    private const int SequenceMatrix = 24;
    private const int SequenceColorRange = 33;

    // Dav1dData: data, sz, ref, then the properties.
    private const int DataSize = 8;

    // Room enough for each struct of the API (Dav1dSettings is 96 bytes, Dav1dPicture under 300, Dav1dData 72).
    private const int StructBytes = 512;

    [LibraryImport(Library)]
    private static partial void dav1d_default_settings(byte* settings);

    [LibraryImport(Library)]
    private static partial int dav1d_open(nint* context, byte* settings);

    [LibraryImport(Library)]
    private static partial void dav1d_close(nint* context);

    [LibraryImport(Library)]
    private static partial byte* dav1d_data_create(byte* data, nuint size);

    [LibraryImport(Library)]
    private static partial void dav1d_data_unref(byte* data);

    [LibraryImport(Library)]
    private static partial int dav1d_send_data(nint context, byte* data);

    [LibraryImport(Library)]
    private static partial int dav1d_get_picture(nint context, byte* picture);

    [LibraryImport(Library)]
    private static partial void dav1d_picture_unref(byte* picture);

    /// <summary>
    /// Decodes the first frame of the AV1 bitstream (OBUs) <paramref name="obus"/>. Null when it is broken, larger than
    /// <paramref name="maxPixels"/>, or when the dav1d library cannot be loaded.
    /// </summary>
    public static YuvPicture? Decode(ReadOnlySpan<byte> obus, long maxPixels)
    {
        if (obus.IsEmpty)
        {
            return null;
        }

        var settings = (byte*)NativeMemory.AllocZeroed(StructBytes);
        var data = (byte*)NativeMemory.AllocZeroed(StructBytes);
        var picture = (byte*)NativeMemory.AllocZeroed(StructBytes);
        nint context = 0;
        try
        {
            dav1d_default_settings(settings);
            *(int*)(settings + SettingsThreads) = 1;
            *(int*)(settings + SettingsFrameDelay) = 1;
            *(int*)(settings + SettingsAllLayers) = 0;
            *(uint*)(settings + SettingsFrameSizeLimit) = (uint)Math.Min(maxPixels, uint.MaxValue);
            if (dav1d_open(&context, settings) < 0 || context == 0)
            {
                return null;
            }

            var buffer = dav1d_data_create(data, (nuint)obus.Length);
            if (buffer is null)
            {
                return null;
            }

            obus.CopyTo(new Span<byte>(buffer, obus.Length));
            if (!NextPicture(context, data, picture))
            {
                return null;
            }

            var result = Copy(picture);
            dav1d_picture_unref(picture);
            return result;
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
        finally
        {
            if (*(nuint*)(data + DataSize) != 0)
            {
                dav1d_data_unref(data);
            }

            if (context != 0)
            {
                dav1d_close(&context);
            }

            NativeMemory.Free(settings);
            NativeMemory.Free(data);
            NativeMemory.Free(picture);
        }
    }

    // Feeds the data and takes the first picture; a stream that yields none after all its data is broken (no endless loop).
    private static bool NextPicture(nint context, byte* data, byte* picture)
    {
        for (var round = 0; round < 64; round++)
        {
            if (*(nuint*)(data + DataSize) != 0)
            {
                var sent = dav1d_send_data(context, data);
                if (sent < 0 && sent != Again)
                {
                    return false;
                }
            }

            var result = dav1d_get_picture(context, picture);
            if (result == 0)
            {
                return true;
            }

            if (result != Again || *(nuint*)(data + DataSize) == 0 && round > 0)
            {
                return false;
            }
        }

        return false;
    }

    private static YuvPicture? Copy(byte* picture)
    {
        var parameters = (int*)(picture + PictureParameters);
        var (width, height, layout, bitDepth) = (parameters[0], parameters[1], parameters[2], parameters[3]);
        if (width <= 0 || height <= 0 || layout is < 0 or > 3 || bitDepth is not (8 or 10 or 12))
        {
            return null;
        }

        var sequence = *(byte**)picture;
        var matrix = sequence is null ? 2 : *(int*)(sequence + SequenceMatrix);
        var fullRange = sequence is not null && sequence[SequenceColorRange] != 0;
        var planes = (void**)(picture + PictureData);
        var strides = (nint*)(picture + PictureStride);
        var chromaWidth = layout is 1 or 2 ? (width + 1) >> 1 : width;
        var chromaHeight = layout == 1 ? (height + 1) >> 1 : height;
        var result = new ushort[layout == 0 ? 1 : 3][];
        for (var plane = 0; plane < result.Length; plane++)
        {
            var (planeWidth, planeHeight) = plane == 0 ? (width, height) : (chromaWidth, chromaHeight);
            var stride = strides[plane == 0 ? 0 : 1];
            var samples = new ushort[(long)planeWidth * planeHeight];
            var source = (byte*)planes[plane];
            for (var y = 0; y < planeHeight; y++)
            {
                var row = source + (y * stride);
                var target = samples.AsSpan(y * planeWidth, planeWidth);
                if (bitDepth == 8)
                {
                    for (var x = 0; x < planeWidth; x++)
                    {
                        target[x] = row[x];
                    }
                }
                else
                {
                    new ReadOnlySpan<ushort>(row, planeWidth).CopyTo(target);
                }
            }

            result[plane] = samples;
        }

        return new YuvPicture
        {
            Width = width,
            Height = height,
            Layout = layout,
            BitDepth = bitDepth,
            Planes = result,
            ChromaWidth = chromaWidth,
            Matrix = matrix,
            FullRange = fullRange,
        };
    }
}
