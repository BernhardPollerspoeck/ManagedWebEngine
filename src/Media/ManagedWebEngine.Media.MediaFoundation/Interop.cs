using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace ManagedWebEngine.Media.MediaFoundation;

// The COM interfaces of Media Foundation this backend calls, as source-generated wrappers ([GeneratedComInterface]). The
// methods are declared in vtable order (mfmediaengine.h, mfobjects.h); slots this backend never calls are placeholders so the
// later slots land right. Methods that return a value instead of an HRESULT are [PreserveSig]; BOOL is int.

[GeneratedComInterface]
[Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3")]
internal partial interface IMFAttributes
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
    void SetDouble(in Guid key, double value);
    void SetGUID(in Guid key, in Guid value);
    void SetString();
    void SetBlob();
    void SetUnknown(in Guid key, nint unknown);
}

[GeneratedComInterface]
[Guid("4d645ace-26aa-4688-9be1-df3516990b93")]
internal partial interface IMFMediaEngineClassFactory
{
    IMFMediaEngine CreateInstance(uint flags, IMFAttributes attributes);
}

[GeneratedComInterface]
[Guid("fee7c112-e776-42b5-9bbf-0048524e2bd5")]
internal partial interface IMFMediaEngineNotify
{
    void EventNotify(uint mediaEvent, nuint param1, uint param2);
}

[GeneratedComInterface]
[Guid("fc0e10d2-ab2a-4501-a951-06bb1075184c")]
internal partial interface IMFMediaError
{
    [PreserveSig]
    ushort GetErrorCode();

    [PreserveSig]
    int GetExtendedErrorCode();
}

[GeneratedComInterface]
[Guid("db71a2fc-078a-414e-9df9-8c2531b0aa6c")]
internal partial interface IMFMediaTimeRange
{
    [PreserveSig]
    uint GetLength();

    double GetStart(uint index);

    double GetEnd(uint index);
}

[GeneratedComInterface]
[Guid("98a1b0bb-03eb-4935-ae7c-93c1fa0e1c93")]
internal unsafe partial interface IMFMediaEngine
{
    IMFMediaError? GetError();
    void SetErrorCode(int error);
    void SetSourceElements(nint elements);
    void SetSource([MarshalAs(UnmanagedType.BStr)] string url);
    void GetCurrentSource();

    [PreserveSig]
    ushort GetNetworkState();

    [PreserveSig]
    int GetPreload();

    void SetPreload(int preload);
    IMFMediaTimeRange GetBuffered();
    void Load();
    int CanPlayType([MarshalAs(UnmanagedType.BStr)] string type);

    [PreserveSig]
    ushort GetReadyState();

    [PreserveSig]
    int IsSeeking();

    [PreserveSig]
    double GetCurrentTime();

    void SetCurrentTime(double time);

    [PreserveSig]
    double GetStartTime();

    [PreserveSig]
    double GetDuration();

    [PreserveSig]
    int IsPaused();

    [PreserveSig]
    double GetDefaultPlaybackRate();

    void SetDefaultPlaybackRate(double rate);

    [PreserveSig]
    double GetPlaybackRate();

    void SetPlaybackRate(double rate);
    void GetPlayed();
    void GetSeekable();

    [PreserveSig]
    int IsEnded();

    [PreserveSig]
    int GetAutoPlay();

    void SetAutoPlay(int autoPlay);

    [PreserveSig]
    int GetLoop();

    void SetLoop(int loop);
    void Play();
    void Pause();

    [PreserveSig]
    int GetMuted();

    void SetMuted(int muted);

    [PreserveSig]
    double GetVolume();

    void SetVolume(double volume);

    [PreserveSig]
    int HasVideo();

    [PreserveSig]
    int HasAudio();

    void GetNativeVideoSize(out uint width, out uint height);
    void GetVideoAspectRatio(out uint width, out uint height);
    void Shutdown();
    void TransferVideoFrame(nint surface, NormalizedRect* source, Rect* destination, Argb* border);

    /// <summary>S_OK with the presentation time (100 ns) of a new frame, S_FALSE when there is none.</summary>
    [PreserveSig]
    int OnVideoStreamTick(out long time);
}

[GeneratedComInterface]
[Guid("83015ead-b1e6-40d0-a98a-37145ffe1ad1")]
internal partial interface IMFMediaEngineEx : IMFMediaEngine
{
    void SetSourceFromByteStream(IMFByteStream byteStream, [MarshalAs(UnmanagedType.BStr)] string url);
}

/// <summary>The byte stream the media engine reads from (implemented by <see cref="MediaByteStream"/>).</summary>
[GeneratedComInterface]
[Guid("ad4c1b00-4bf7-422f-9175-756693d9130d")]
internal unsafe partial interface IMFByteStream
{
    uint GetCapabilities();
    ulong GetLength();
    void SetLength(ulong length);
    ulong GetCurrentPosition();
    void SetCurrentPosition(ulong position);
    int IsEndOfStream();
    uint Read(byte* buffer, uint count);
    void BeginRead(byte* buffer, uint count, nint callback, nint state);
    uint EndRead(nint result);
    uint Write(byte* buffer, uint count);
    void BeginWrite(byte* buffer, uint count, nint callback, nint state);
    uint EndWrite(nint result);
    ulong Seek(int origin, long offset, uint flags);
    void Flush();
    void Close();
}

[StructLayout(LayoutKind.Sequential)]
internal struct NormalizedRect
{
    public float Left, Top, Right, Bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Rect
{
    public int Left, Top, Right, Bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Argb
{
    public byte Blue, Green, Red, Alpha;
}

/// <summary>The flat functions, GUIDs and constants of Media Foundation and COM.</summary>
internal static partial class MF
{
    public const uint Version = 0x00020070; // MF_SDK_VERSION << 16 | MF_API_VERSION
    public const int SFalse = 1;
    public const int ENotImpl = unchecked((int)0x80004001);
    public const int EFail = unchecked((int)0x80004005);
    public const uint ClsctxInprocServer = 0x1;
    public const uint DxgiFormatB8G8R8A8Unorm = 87;
    public const int PreloadAutomatic = 4;

    // MF_MEDIA_ENGINE_EVENT
    public const uint EventProgress = 2;
    public const uint EventError = 5;
    public const uint EventLoadedMetadata = 10;
    public const uint EventLoadedData = 11;
    public const uint EventWaiting = 12;
    public const uint EventCanPlay = 14;
    public const uint EventCanPlayThrough = 15;
    public const uint EventSeeked = 17;
    public const uint EventTimeUpdate = 18;
    public const uint EventEnded = 19;
    public const uint EventDurationChange = 21;
    public const uint EventFormatChange = 1000;

    public static readonly Guid ClsidMediaEngineClassFactory = new("b44392da-499b-446b-a4cb-005fead0e6d5");
    public static readonly Guid MediaEngineCallback = new("c60381b8-83a4-41f8-a3d0-de05076849a9");
    public static readonly Guid MediaEngineDxgiManager = new("065702da-1094-486d-8617-ee7cc4ee4648");
    public static readonly Guid MediaEngineVideoOutputFormat = new("5066893c-8cf9-42bc-8b8a-472212e52726");

    /// <summary>The COM wrappers of every object this backend hands to Media Foundation or gets from it.</summary>
    public static readonly StrategyBasedComWrappers ComWrappers = new();

    [LibraryImport("mfplat.dll")]
    public static partial int MFStartup(uint version, uint flags);

    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateAttributes(out IMFAttributes attributes, uint initialSize);

    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateDXGIDeviceManager(out uint resetToken, out nint manager);

    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateAsyncResult(nint objectUnknown, nint callback, nint state, out nint result);

    [LibraryImport("mfplat.dll")]
    public static partial int MFInvokeCallback(nint result);

    [LibraryImport("ole32.dll")]
    public static partial int CoIncrementMTAUsage(out nint cookie);

    [LibraryImport("ole32.dll")]
    public static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    /// <summary>IMFAsyncResult::SetStatus (slot 5: IUnknown, GetState, GetStatus, SetStatus).</summary>
    public static unsafe void SetAsyncStatus(nint result, int status) =>
        ((delegate* unmanaged<nint, int, int>)(*(void***)result)[5])(result, status);

    /// <summary>The managed wrapper of the COM object <paramref name="instance"/> as <typeparamref name="T"/>; takes over no reference.</summary>
    public static T Wrap<T>(nint instance) => (T)ComWrappers.GetOrCreateObjectForComInstance(instance, CreateObjectFlags.UniqueInstance);

    /// <summary>The IUnknown of a managed COM object (a reference the caller releases).</summary>
    public static nint Unknown(object instance) => ComWrappers.GetOrCreateComInterfaceForObject(instance, CreateComInterfaceFlags.None);

    public static void Check(int hresult, string what)
    {
        if (hresult < 0)
        {
            throw new COMException($"{what} failed (HRESULT 0x{hresult:X8}).", hresult);
        }
    }
}
