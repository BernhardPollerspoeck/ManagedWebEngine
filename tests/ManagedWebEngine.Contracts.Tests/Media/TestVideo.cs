using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// The test video of the Media Foundation backend, written at test time with the Media Foundation sink writer (no binary
/// fixture): an H.264 MP4 of <see cref="Width"/> by <see cref="Height"/> at 30 frames per second, <see cref="Seconds"/>
/// long, green in its first half and blue in its second; and the same video as fragmented MP4 (#1205, the segment mode), a
/// key frame every half second, with the sink writer's fragmented MP4 container.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class TestVideo
{
    public const int Width = 320;
    public const int Height = 240;
    public const double Seconds = 2;
    private const int FramesPerSecond = 30;

    private static readonly Lazy<byte[]> Mp4 = new(() => Write(fragmented: false));
    private static readonly Lazy<byte[]> FragmentedMp4 = new(() => Write(fragmented: true));

    public static byte[] Bytes => Mp4.Value;

    /// <summary>The video as fragmented MP4: an initialization segment (ftyp, moov), then moof+mdat fragments.</summary>
    public static byte[] FragmentedBytes => FragmentedMp4.Value;

    /// <summary>The colour (B, G, R) of the frames at <paramref name="time"/>.</summary>
    public static (byte B, byte G, byte R) ColorAt(double time) => time < Seconds / 2 ? ((byte)0, (byte)255, (byte)0) : ((byte)255, (byte)0, (byte)0);

    private static unsafe byte[] Write(bool fragmented)
    {
        Check(MFStartup(0x00020070, 0), "MFStartup");
        var path = Path.Combine(Path.GetTempPath(), $"mwe-test-video-{Guid.NewGuid():N}.mp4");
        try
        {
            // The sink writer's attributes: a media type serves as the attribute store (IMFMediaType is an IMFAttributes).
            Check(MFCreateMediaType(out var attributes), "MFCreateMediaType");
            if (fragmented)
            {
                attributes.SetGUID(in TranscodeContainerType, in ContainerTypeFmpeg4);
            }

            var attributesPointer = (nint)ComInterfaceMarshaller<IMFMediaType>.ConvertToUnmanaged(attributes);
            IMFSinkWriter writer;
            try
            {
                Check(MFCreateSinkWriterFromURL(path, 0, attributesPointer, out writer), "MFCreateSinkWriterFromURL");
            }
            finally
            {
                ComInterfaceMarshaller<IMFMediaType>.Free((void*)attributesPointer);
            }

            var output = CreateType(VideoFormatH264);
            output.SetUINT32(in AvgBitrate, 800_000);
            if (fragmented)
            {
                output.SetUINT32(in MaxKeyframeSpacing, FramesPerSecond / 2);
            }

            var stream = writer.AddStream(output);
            writer.SetInputMediaType(stream, CreateType(VideoFormatRgb32), 0);
            writer.BeginWriting();

            var frameCount = (int)(Seconds * FramesPerSecond);
            for (var i = 0; i < frameCount; i++)
            {
                var start = i * 10_000_000L / FramesPerSecond;
                var end = (i + 1) * 10_000_000L / FramesPerSecond;
                Check(MFCreateMemoryBuffer(Width * Height * 4, out var buffer), "MFCreateMemoryBuffer");
                buffer.Lock(out var pixels, out _);
                var (b, g, r) = ColorAt(start / 10_000_000.0);
                for (var p = 0; p < Width * Height; p++)
                {
                    pixels[p * 4] = b;
                    pixels[p * 4 + 1] = g;
                    pixels[p * 4 + 2] = r;
                    pixels[p * 4 + 3] = 255;
                }

                buffer.Unlock();
                buffer.SetCurrentLength(Width * Height * 4);
                Check(MFCreateSample(out var sample), "MFCreateSample");
                sample.AddBuffer(buffer);
                sample.SetSampleTime(start);
                sample.SetSampleDuration(end - start);
                writer.WriteSample(stream, sample);
            }

            writer.Finalize_();
            return File.ReadAllBytes(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static IMFMediaType CreateType(Guid subtype)
    {
        Check(MFCreateMediaType(out var type), "MFCreateMediaType");
        type.SetGUID(in MajorType, in MediaTypeVideo);
        type.SetGUID(in Subtype, in subtype);
        type.SetUINT32(in InterlaceMode, 2); // MFVideoInterlace_Progressive
        type.SetUINT64(in FrameSize, ((ulong)Width << 32) | Height);
        type.SetUINT64(in FrameRate, ((ulong)FramesPerSecond << 32) | 1);
        type.SetUINT64(in PixelAspectRatio, (1UL << 32) | 1);
        return type;
    }

    private static void Check(int hresult, string what) =>
        Assert.True(hresult >= 0, $"{what} failed (HRESULT 0x{hresult:X8}); the test video needs Media Foundation (on Windows Server the Media Foundation feature).");

    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MediaTypeVideo = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid VideoFormatH264 = new("34363248-0000-0010-8000-00aa00389b71");
    private static readonly Guid VideoFormatRgb32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid AvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid TranscodeContainerType = new("150ff23f-4abc-478b-ac4f-e1916fba1cca");
    private static readonly Guid ContainerTypeFmpeg4 = new("9ba876f1-419f-4b77-a1e0-35959d9d4004");
    private static readonly Guid MaxKeyframeSpacing = new("c16eb52b-73a1-476f-8d62-839d6a020652");
    private static readonly Guid PixelAspectRatio = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");

    [LibraryImport("mfplat.dll")]
    private static partial int MFStartup(uint version, uint flags);

    [LibraryImport("mfreadwrite.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MFCreateSinkWriterFromURL(string url, nint byteStream, nint attributes, out IMFSinkWriter writer);

    [LibraryImport("mfplat.dll")]
    private static partial int MFCreateMediaType(out IMFMediaType type);

    [LibraryImport("mfplat.dll")]
    private static partial int MFCreateSample(out IMFSample sample);

    [LibraryImport("mfplat.dll")]
    private static partial int MFCreateMemoryBuffer(int maxLength, out IMFMediaBuffer buffer);

    // The sink writer's interfaces in vtable order (mfreadwrite.h, mfobjects.h); unused slots are placeholders.

    [GeneratedComInterface]
    [Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d")]
    internal partial interface IMFSinkWriter
    {
        uint AddStream(IMFMediaType targetType);
        void SetInputMediaType(uint streamIndex, IMFMediaType inputType, nint encodingParameters);
        void BeginWriting();
        void WriteSample(uint streamIndex, IMFSample sample);
        void SendStreamTick();
        void PlaceMarker();
        void NotifyEndOfSegment();
        void Flush();

        // IMFSinkWriter::Finalize; the name Finalize is taken by object.
        void Finalize_();
    }

    /// <summary>IMFMediaType: its IMFAttributes slots (only the setters used).</summary>
    [GeneratedComInterface]
    [Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555")]
    internal partial interface IMFMediaType
    {
        void GetItem();
        void GetItemType();
        void CompareItem();
        void Compare();
        void GetUINT32();
        void GetUINT64();
        void GetDouble();
        void GetGUID();
        void GetStringLength();
        void GetString();
        void GetAllocatedString();
        void GetBlobSize();
        void GetBlob();
        void GetAllocatedBlob();
        void GetUnknown();
        void SetItem();
        void DeleteItem();
        void DeleteAllItems();
        void SetUINT32(in Guid key, uint value);
        void SetUINT64(in Guid key, ulong value);
        void SetDouble();
        void SetGUID(in Guid key, in Guid value);
    }

    /// <summary>IMFSample: 30 IMFAttributes slots, then its own.</summary>
    [GeneratedComInterface]
    [Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4")]
    internal partial interface IMFSample
    {
        void A0(); void A1(); void A2(); void A3(); void A4(); void A5(); void A6(); void A7(); void A8(); void A9();
        void A10(); void A11(); void A12(); void A13(); void A14(); void A15(); void A16(); void A17(); void A18(); void A19();
        void A20(); void A21(); void A22(); void A23(); void A24(); void A25(); void A26(); void A27(); void A28(); void A29();
        void GetSampleFlags();
        void SetSampleFlags();
        void GetSampleTime();
        void SetSampleTime(long time);
        void GetSampleDuration();
        void SetSampleDuration(long duration);
        void GetBufferCount();
        void GetBufferByIndex();
        void ConvertToContiguousBuffer();
        void AddBuffer(IMFMediaBuffer buffer);
    }

    [GeneratedComInterface]
    [Guid("045fa593-8799-42b8-bc8d-8968c6453507")]
    internal unsafe partial interface IMFMediaBuffer
    {
        // Lock(BYTE** buffer, DWORD* maxLength, DWORD* currentLength): the last out parameter is the return value.
        int Lock(out byte* buffer, out int maxLength);
        void Unlock();
        void GetCurrentLength();
        void SetCurrentLength(int length);
    }
}
