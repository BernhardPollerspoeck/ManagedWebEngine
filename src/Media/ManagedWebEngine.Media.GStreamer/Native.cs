using System.Runtime.InteropServices;

namespace ManagedWebEngine.Media.GStreamer;

/// <summary>
/// The thin bindings of the GStreamer, GObject and GLib functions the backend calls (P/Invoke, no binding package). The
/// libraries are the system's (LGPL, linked dynamically, never shipped); <see cref="TryLoad"/> tells whether they are there.
/// Only non-variadic functions: properties go through <c>gst_util_set_object_arg</c> or a GValue.
/// </summary>
internal static unsafe partial class Native
{
    private const string Gst = "libgstreamer-1.0.so.0";
    private const string GstApp = "libgstapp-1.0.so.0";
    private const string GObject = "libgobject-2.0.so.0";
    private const string GLib = "libglib-2.0.so.0";

    // GstState
    public const int StateNull = 1, StatePaused = 3, StatePlaying = 4;

    // GstFormat, GstSeekFlags (FLUSH | ACCURATE), GstSeekType
    public const int FormatTime = 3;
    public const int SeekFlushAccurate = 1 | 2;
    public const int SeekTypeNone = 0, SeekTypeSet = 1;

    // GstAppStreamType, GstMapFlags
    public const int StreamTypeStream = 0, StreamTypeRandomAccess = 2;
    public const int MapRead = 1;

    // The ABI offsets of the public structs GstMessage (type, after the 64-byte GstMiniObject), GstBuffer (pts) and
    // GstMapInfo (data, size), and GError (domain, code, message); stable through GStreamer 1.x.
    public const int MessageTypeOffset = 64;
    public const int BufferPtsOffset = 72, BufferDurationOffset = 88;
    public const int MapInfoSize = 104, MapInfoDataOffset = 16, MapInfoSizeOffset = 24;

    // WebCodecs (#1512): GstMiniObject's flags, GST_BUFFER_FLAG_DELTA_UNIT and GST_CLOCK_TIME_NONE; stable through
    // GStreamer 1.x as the offsets above (GstBuffer's duration is above, the message type ERROR the capture backend's, below).
    public const int MiniObjectFlagsOffset = 16;
    public const uint BufferFlagDeltaUnit = 1 << 13;
    public const long ClockTimeNone = -1;
    private const string GstVideo = "libgstvideo-1.0.so.0";

    /// <summary>True if the GStreamer core, app, GObject and GLib libraries of the system can be loaded.</summary>
    public static bool TryLoad()
    {
        foreach (var name in new[] { GLib, GObject, Gst, GstApp })
        {
            if (!NativeLibrary.TryLoad(name, out _))
            {
                return false;
            }
        }

        return true;
    }

    [LibraryImport(Gst)]
    public static partial int gst_init_check(nint argc, nint argv, out nint error);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint gst_element_factory_find(string name);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint gst_element_factory_make(string factory, string? name);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint gst_parse_launch(string description, out nint error);

    [LibraryImport(Gst)]
    public static partial int gst_element_set_state(nint element, int state);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint gst_bin_get_by_name(nint bin, string name);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint gst_element_get_static_pad(nint element, string name);

    [LibraryImport(Gst)]
    public static partial nint gst_pad_get_current_caps(nint pad);

    /// <summary>A probe on a pad (#1514, the screen's frame rate limit): returns its id, 0 when it failed.</summary>
    [LibraryImport(Gst)]
    public static partial ulong gst_pad_add_probe(nint pad, int mask, nint callback, nint userData, nint destroy);

    /// <summary>GST_PAD_PROBE_TYPE_BUFFER; GST_PAD_PROBE_DROP and _OK; the data of GstPadProbeInfo (after type and id).</summary>
    public const int PadProbeTypeBuffer = 1 << 4, PadProbeDrop = 0, PadProbeOk = 1, PadProbeInfoDataOffset = 16;

    [LibraryImport(Gst)]
    public static partial nint gst_query_new_latency();

    [LibraryImport(Gst)]
    public static partial int gst_bin_recalculate_latency(nint bin);

    [LibraryImport(Gst)]
    public static partial int gst_element_query(nint element, nint query);

    [LibraryImport(Gst)]
    public static partial void gst_query_parse_latency(nint query, out int live, out ulong minLatency, out ulong maxLatency);

    [LibraryImport(Gst)]
    public static partial nuint gst_element_get_type();

    [LibraryImport(Gst)]
    public static partial nint gst_element_get_bus(nint element);

    [LibraryImport(Gst)]
    public static partial nint gst_bus_timed_pop(nint bus, ulong timeout);

    [LibraryImport(Gst)]
    public static partial void gst_object_unref(nint obj);

    [LibraryImport(Gst)]
    public static partial void gst_mini_object_unref(nint obj);

    [LibraryImport(Gst)]
    public static partial void gst_message_parse_error(nint message, out nint error, out nint debug);

    [LibraryImport(Gst)]
    public static partial void gst_message_parse_buffering(nint message, out int percent);

    [LibraryImport(Gst)]
    public static partial nint gst_message_get_structure(nint message);

    [LibraryImport(Gst)]
    public static partial nint gst_structure_get_name(nint structure);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint gst_structure_get_string(nint structure, string field);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int gst_structure_get_int(nint structure, string field, out int value);

    [LibraryImport(Gst)]
    public static partial int gst_element_query_duration(nint element, int format, out long duration);

    [LibraryImport(Gst)]
    public static partial int gst_element_query_position(nint element, int format, out long position);

    [LibraryImport(Gst)]
    public static partial int gst_element_seek(nint element, double rate, int format, int flags, int startType, long start, int stopType, long stop);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial void gst_util_set_object_arg(nint obj, string name, string value);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint gst_caps_from_string(string caps);

    [LibraryImport(Gst)]
    public static partial nint gst_caps_get_structure(nint caps, uint index);

    [LibraryImport(Gst)]
    public static partial nint gst_buffer_new_allocate(nint allocator, nuint size, nint parameters);

    [LibraryImport(Gst)]
    public static partial nuint gst_buffer_fill(nint buffer, nuint offset, byte* source, nuint size);

    [LibraryImport(Gst)]
    public static partial int gst_buffer_map(nint buffer, byte* info, int flags);

    [LibraryImport(Gst)]
    public static partial void gst_buffer_unmap(nint buffer, byte* info);

    [LibraryImport(Gst)]
    public static partial nint gst_sample_get_buffer(nint sample);

    [LibraryImport(Gst)]
    public static partial nint gst_sample_get_caps(nint sample);

    [LibraryImport(GstApp)]
    public static partial void gst_app_sink_set_caps(nint appsink, nint caps);

    [LibraryImport(GstApp)]
    public static partial void gst_app_sink_set_callbacks(nint appsink, nint* callbacks, nint userData, nint notify);

    [LibraryImport(GstApp)]
    public static partial nint gst_app_sink_pull_preroll(nint appsink);

    [LibraryImport(GstApp)]
    public static partial nint gst_app_sink_pull_sample(nint appsink);

    [LibraryImport(GstApp)]
    public static partial void gst_app_src_set_callbacks(nint appsrc, nint* callbacks, nint userData, nint notify);

    [LibraryImport(GstApp)]
    public static partial void gst_app_src_set_size(nint appsrc, long size);

    [LibraryImport(GstApp)]
    public static partial void gst_app_src_set_stream_type(nint appsrc, int type);

    [LibraryImport(GstApp)]
    public static partial int gst_app_src_push_buffer(nint appsrc, nint buffer);

    [LibraryImport(GstApp)]
    public static partial int gst_app_src_end_of_stream(nint appsrc);

    [LibraryImport(Gst)]
    public static partial int gst_element_send_event(nint element, nint gstEvent);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint gst_structure_get_value(nint structure, string field);

    // The capture backend (#1505): the device monitor, its devices, and a pipeline of a source element and a parsed bin.
    // GstMessageType's DEVICE_ADDED and DEVICE_REMOVED (GST_MESSAGE_EXTENDED + 1 and + 2), EOS and ERROR.
    public const int MessageEos = 1, MessageError = 2;
    public const int MessageDeviceAdded = unchecked((int)0x80000001), MessageDeviceRemoved = unchecked((int)0x80000002);

    [LibraryImport(Gst)]
    public static partial nint gst_device_monitor_new();

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial uint gst_device_monitor_add_filter(nint monitor, string classes, nint caps);

    [LibraryImport(Gst)]
    public static partial int gst_device_monitor_start(nint monitor);

    [LibraryImport(Gst)]
    public static partial void gst_device_monitor_stop(nint monitor);

    [LibraryImport(Gst)]
    public static partial nint gst_device_monitor_get_bus(nint monitor);

    [LibraryImport(Gst)]
    public static partial nint gst_device_monitor_get_devices(nint monitor);

    [LibraryImport(Gst)]
    public static partial nint gst_device_get_display_name(nint device);

    [LibraryImport(Gst)]
    public static partial nint gst_device_get_device_class(nint device);

    [LibraryImport(Gst)]
    public static partial nint gst_device_get_caps(nint device);

    [LibraryImport(Gst)]
    public static partial nint gst_device_get_properties(nint device);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint gst_device_create_element(nint device, string? name);

    [LibraryImport(Gst)]
    public static partial void gst_message_parse_device_added(nint message, out nint device);

    [LibraryImport(Gst)]
    public static partial void gst_message_parse_device_removed(nint message, out nint device);

    [LibraryImport(Gst)]
    public static partial nint gst_bus_timed_pop_filtered(nint bus, ulong timeout, int types);

    [LibraryImport(Gst)]
    public static partial nint gst_bus_pop_filtered(nint bus, int types);

    [LibraryImport(Gst)]
    public static partial uint gst_caps_get_size(nint caps);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int gst_structure_get_fraction(nint structure, string field, out int numerator, out int denominator);

    [LibraryImport(Gst)]
    public static partial void gst_structure_free(nint structure);

    [LibraryImport(Gst)]
    public static partial nint gst_structure_copy(nint structure);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int gst_structure_fixate_field_nearest_int(nint structure, string field, int target);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int gst_structure_fixate_field_nearest_fraction(nint structure, string field, int numerator, int denominator);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint gst_pipeline_new(string? name);

    [LibraryImport(Gst, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint gst_parse_bin_from_description(string description, int ghostUnlinkedPads, out nint error);

    [LibraryImport(Gst)]
    public static partial int gst_bin_add(nint bin, nint element);

    [LibraryImport(Gst)]
    public static partial int gst_element_link(nint source, nint destination);

    [LibraryImport(GstApp)]
    public static partial nint gst_app_sink_try_pull_sample(nint appsink, ulong timeout);

    [LibraryImport(GstApp)]
    public static partial int gst_app_sink_is_eos(nint appsink);

    [LibraryImport(GstVideo)]
    public static partial nint gst_video_event_new_upstream_force_key_unit(ulong runningTime, int allHeaders, uint count);

    [LibraryImport(GObject)]
    public static partial nint g_value_get_boxed(nint value);

    [LibraryImport(GLib)]
    public static partial void g_list_free(nint list);

    /// <summary>A string GStreamer allocated, freed with g_free; null for a null pointer.</summary>
    public static string? TakeString(nint text)
    {
        if (text == 0)
        {
            return null;
        }

        var value = Marshal.PtrToStringUTF8(text);
        g_free(text);
        return value;
    }

    [LibraryImport(GObject, StringMarshalling = StringMarshalling.Utf8)]
    public static partial ulong g_signal_connect_data(nint instance, string signal, nint handler, nint data, nint destroy, int flags);

    [LibraryImport(GObject)]
    public static partial nint g_value_init(byte* value, nuint type);

    [LibraryImport(GObject)]
    public static partial void g_value_set_object(byte* value, nint obj);

    [LibraryImport(GObject)]
    public static partial void g_value_unset(byte* value);

    [LibraryImport(GObject, StringMarshalling = StringMarshalling.Utf8)]
    public static partial void g_object_set_property(nint obj, string name, byte* value);

    [LibraryImport(GLib)]
    public static partial void g_error_free(nint error);

    [LibraryImport(GLib)]
    public static partial void g_free(nint memory);

    [LibraryImport(GLib)]
    public static partial nint g_quark_to_string(uint quark);

    /// <summary>
    /// Sets an element property of <paramref name="target"/> (a GObject) to the element <paramref name="value"/> through a
    /// GValue of GstElement's type (a GValue of a base type would not convert to the property's type).
    /// </summary>
    public static void SetElementProperty(nint target, string name, nint value)
    {
        var gvalue = stackalloc byte[24];
        new Span<byte>(gvalue, 24).Clear();
        g_value_init(gvalue, gst_element_get_type());
        g_value_set_object(gvalue, value);
        g_object_set_property(target, name, gvalue);
        g_value_unset(gvalue);
    }

    /// <summary>Reads a GError (domain, code, message) and frees it.</summary>
    public static (string Domain, int Code, string Message) TakeError(nint error)
    {
        if (error == 0)
        {
            return (string.Empty, 0, string.Empty);
        }

        var domain = Marshal.PtrToStringUTF8(g_quark_to_string((uint)Marshal.ReadInt32(error, 0))) ?? string.Empty;
        var code = Marshal.ReadInt32(error, 4);
        var message = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(error, 8)) ?? string.Empty;
        g_error_free(error);
        return (domain, code, message);
    }
}
