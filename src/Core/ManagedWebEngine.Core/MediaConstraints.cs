using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ManagedWebEngine.Media;

namespace ManagedWebEngine.Core;

/// <summary>
/// The constraints of getUserMedia and applyConstraints (#1506; Media Capture and Streams §3.4 "SelectSettings", simplified):
/// a MediaTrackConstraints object as JSON picks the device of a kind and its settings. A bare value is ideal, an object holds
/// min, max, exact and ideal; required ones (min, max, exact) a device cannot meet rule it out, the ideal ones rank the rest by
/// fitness distance (the first device wins a tie). width, height, frameRate and aspectRatio pick the camera's settings within its
/// capabilities (1 up to its largest format; the backend scales), sampleRate and channelCount the microphone's; deviceId and
/// groupId match the ids as the page sees them (<see cref="IdFor"/>). echoCancellation, noiseSuppression and autoGainControl
/// are taken and never applied, and the settings say false. The advanced sets are not evaluated. Engine-neutral: the realm's
/// bindings pass the JSON through.
/// </summary>
internal static class MediaConstraints
{
    /// <summary>A camera's settings when the page asks for none: 640×480 at 30 fps, as Chrome.</summary>
    public const int DefaultWidth = 640, DefaultHeight = 480;

    public const double DefaultFrameRate = 30;

    /// <summary>A microphone's settings when the page asks for none: 48 kHz mono, as Chrome.</summary>
    public const int DefaultSampleRate = 48_000, DefaultChannels = 1;

    /// <summary>The device and settings a constraint set picked.</summary>
    public sealed record Selection(CaptureDevice Device, VideoCaptureSettings? Video, AudioCaptureSettings? Audio, double Distance);

    /// <summary>
    /// The devices of <paramref name="kind"/> that meet <paramref name="constraints"/> (a MediaTrackConstraints object, or null
    /// for none), best first, with their settings; empty with the name of a constraint none of them meets in
    /// <paramref name="failed"/> (null when there is no device of the kind at all).
    /// </summary>
    public static List<Selection> Select(IEnumerable<CaptureDevice> devices, CaptureDeviceKind kind, JsonObject? constraints, string scope,
        out string? failed)
    {
        failed = null;
        var fitting = new List<Selection>();
        foreach (var device in devices.Where(d => d.Kind == kind))
        {
            var selection = Fit(device, constraints, scope, out var constraint);
            if (selection is null)
            {
                failed ??= constraint;
            }
            else
            {
                fitting.Add(selection);
            }
        }

        if (fitting.Count > 0)
        {
            failed = null;
        }

        // A stable sort: the first device wins a tie.
        return [.. fitting.OrderBy(s => s.Distance)];
    }

    /// <summary><paramref name="device"/> with the settings that meet <paramref name="constraints"/> best; null with the failed constraint.</summary>
    public static Selection? Fit(CaptureDevice device, JsonObject? constraints, string scope, out string? failed)
    {
        failed = null;
        var distance = 0.0;
        foreach (var (name, ids) in new[] { ("deviceId", IdFor(scope, device.Id)), ("groupId", IdFor(scope, device.GroupId)) })
        {
            if (Strings(constraints, name) is { } wanted)
            {
                if (wanted.Exact is { } exact && !exact.Contains(ids))
                {
                    failed = name;
                    return null;
                }

                distance += wanted.Ideal is { } ideal && !ideal.Contains(ids) ? 1 : 0;
            }
        }

        if (Strings(constraints, "facingMode") is { } facing)
        {
            // Desktop devices face no known way.
            if (facing.Exact is not null)
            {
                failed = "facingMode";
                return null;
            }

            distance += facing.Ideal is not null ? 1 : 0;
        }

        if (device.Kind == CaptureDeviceKind.VideoInput)
        {
            var (maxWidth, maxHeight, maxRate) = VideoLimits(device);
            if (!Pick(constraints, "width", 1, maxWidth, DefaultWidth, ref distance, out var width)
                || !Pick(constraints, "height", 1, maxHeight, DefaultHeight, ref distance, out var height)
                || !Pick(constraints, "frameRate", 1, Math.Max(1, maxRate), DefaultFrameRate, ref distance, out var rate))
            {
                failed = FirstFailed(constraints, ["width", "height", "frameRate"], (1, maxWidth), (1, maxHeight), (1, Math.Max(1, maxRate)));
                return null;
            }

            if (Number(constraints, "aspectRatio") is { } ratio)
            {
                // The height follows the wanted ratio where the height's own range allows it.
                var wantedRatio = ratio.Exact ?? ratio.Ideal ?? Math.Clamp(width / height, ratio.Min ?? 0, ratio.Max ?? double.MaxValue);
                var (low, high) = Range(constraints, "height", 1, maxHeight);
                height = Math.Clamp(Math.Round(width / wantedRatio), low, high);
                var actual = width / height;
                if ((ratio.Exact is { } exact && Math.Abs(actual - exact) > 0.01) || actual < (ratio.Min ?? 0) - 0.01
                    || actual > (ratio.Max ?? double.MaxValue) + 0.01)
                {
                    failed = "aspectRatio";
                    return null;
                }

                distance += ratio.Ideal is { } ideal ? Distance(ideal, actual) : 0;
            }

            return new Selection(device, new VideoCaptureSettings((int)Math.Round(width), (int)Math.Round(height), rate), null, distance);
        }

        var (minRate, maxSampleRate, maxChannels) = AudioLimits(device);
        if (!Pick(constraints, "sampleRate", minRate, maxSampleRate, DefaultSampleRate, ref distance, out var sampleRate)
            || !Pick(constraints, "channelCount", 1, Math.Max(1, maxChannels), DefaultChannels, ref distance, out var channels))
        {
            failed = FirstFailed(constraints, ["sampleRate", "channelCount"], (minRate, maxSampleRate), (1, Math.Max(1, maxChannels)));
            return null;
        }

        return new Selection(device, null, new AudioCaptureSettings((int)Math.Round(sampleRate), (int)Math.Round(channels)), distance);
    }

    /// <summary>
    /// The id of a device as a page sees it: a hash of <paramref name="scope"/> (the engine's secret salt and the document's
    /// origin, <see cref="EngineServices.CaptureIdSalt"/>) and the backend's id, 64 hex digits as Chrome's. Without the salt a
    /// page could compute the id of a guessed device (/dev/video0) itself, and sites could match their visitors by it.
    /// </summary>
    public static string IdFor(string scope, string id) =>
        id.Length == 0 ? string.Empty : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scope + "\n" + id)));

    /// <summary>The settings of a track on <paramref name="selection"/>'s device (MediaTrackSettings), as JSON.</summary>
    public static JsonObject Settings(Selection selection, string scope)
    {
        var settings = new JsonObject
        {
            ["deviceId"] = IdFor(scope, selection.Device.Id),
            ["groupId"] = IdFor(scope, selection.Device.GroupId),
        };
        if (selection.Video is { } video)
        {
            settings["width"] = video.Width;
            settings["height"] = video.Height;
            settings["frameRate"] = video.FrameRate;
            settings["aspectRatio"] = Math.Round((double)video.Width / video.Height, 10);
            settings["resizeMode"] = selection.Device.Formats.Any(f => f.Width == video.Width && f.Height == video.Height && f.FrameRate == video.FrameRate)
                ? "none" : "crop-and-scale";
        }
        else if (selection.Audio is { } audio)
        {
            settings["sampleRate"] = audio.SampleRate;
            settings["channelCount"] = audio.Channels;
            settings["sampleSize"] = 16;
            settings["latency"] = 0.01;
            // Taken, never applied (no echo or noise suppression, no gain control).
            settings["echoCancellation"] = false;
            settings["autoGainControl"] = false;
            settings["noiseSuppression"] = false;
        }

        return settings;
    }

    /// <summary>The capabilities of <paramref name="device"/> (MediaTrackCapabilities), as JSON.</summary>
    public static JsonObject Capabilities(CaptureDevice device, string scope)
    {
        var capabilities = new JsonObject
        {
            ["deviceId"] = IdFor(scope, device.Id),
            ["groupId"] = IdFor(scope, device.GroupId),
        };
        if (device.Kind == CaptureDeviceKind.VideoInput)
        {
            var (maxWidth, maxHeight, maxRate) = VideoLimits(device);
            capabilities["width"] = new JsonObject { ["min"] = 1, ["max"] = maxWidth };
            capabilities["height"] = new JsonObject { ["min"] = 1, ["max"] = maxHeight };
            capabilities["frameRate"] = new JsonObject { ["min"] = 1.0, ["max"] = Math.Max(1, maxRate) };
            capabilities["aspectRatio"] = new JsonObject { ["min"] = Math.Round(1.0 / maxHeight, 10), ["max"] = (double)maxWidth };
            capabilities["resizeMode"] = new JsonArray("none", "crop-and-scale");
        }
        else
        {
            var (minRate, maxRate, maxChannels) = AudioLimits(device);
            capabilities["sampleRate"] = new JsonObject { ["min"] = minRate, ["max"] = maxRate };
            capabilities["channelCount"] = new JsonObject { ["min"] = 1, ["max"] = Math.Max(1, maxChannels) };
            capabilities["sampleSize"] = new JsonObject { ["min"] = 16, ["max"] = 16 };
            capabilities["echoCancellation"] = new JsonArray(false, true);
            capabilities["autoGainControl"] = new JsonArray(false, true);
            capabilities["noiseSuppression"] = new JsonArray(false, true);
        }

        return capabilities;
    }

    /// <summary>The constraints JSON as an object; null for anything else (true, a missing member).</summary>
    public static JsonObject? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A camera's largest size and frame rate (1920×1080 at 30 fps for one that lists no format), the range the constraints
    // pick from and the capabilities report; the backend scales below.
    private static (int Width, int Height, double FrameRate) VideoLimits(CaptureDevice device) => device.Formats.Count == 0
        ? (1920, 1080, 30.0)
        : (device.Formats.Max(f => f.Width), device.Formats.Max(f => f.Height), device.Formats.Max(f => f.FrameRate));

    // A microphone's sample rates and most channels (48 kHz stereo for one that lists no format).
    private static (int MinRate, int MaxRate, int Channels) AudioLimits(CaptureDevice device) => device.Formats.Count == 0
        ? (DefaultSampleRate, DefaultSampleRate, 2)
        : (device.Formats.Min(f => f.SampleRate), device.Formats.Max(f => f.SampleRate), device.Formats.Max(f => f.Channels));

    private readonly record struct NumberConstraint(double? Min, double? Max, double? Exact, double? Ideal);

    private sealed record StringConstraint(string[]? Exact, string[]? Ideal);

    // Picks a numeric setting within the capability [low, high] and the constraint's required range, nearest its ideal (else
    // the default); false when the required range and the capability do not meet.
    private static bool Pick(JsonObject? constraints, string name, double low, double high, double fallback, ref double distance, out double value)
    {
        var (min, max) = Range(constraints, name, low, high);
        value = 0;
        if (min > max)
        {
            return false;
        }

        var wanted = Number(constraints, name);
        value = Math.Clamp(wanted?.Ideal ?? fallback, min, max);
        if (wanted?.Ideal is { } ideal)
        {
            distance += Distance(ideal, value);
        }

        return true;
    }

    private static (double Min, double Max) Range(JsonObject? constraints, string name, double low, double high)
    {
        var wanted = Number(constraints, name);
        var min = Math.Max(low, Math.Max(wanted?.Min ?? double.MinValue, wanted?.Exact ?? double.MinValue));
        var max = Math.Min(high, Math.Min(wanted?.Max ?? double.MaxValue, wanted?.Exact ?? double.MaxValue));
        return (min, max);
    }

    private static string FirstFailed(JsonObject? constraints, string[] names, params (double Low, double High)[] capabilities)
    {
        for (var i = 0; i < names.Length; i++)
        {
            var (min, max) = Range(constraints, names[i], capabilities[i].Low, capabilities[i].High);
            if (min > max)
            {
                return names[i];
            }
        }

        return names[0];
    }

    private static double Distance(double ideal, double actual) =>
        ideal == actual ? 0 : Math.Abs(ideal - actual) / Math.Max(Math.Abs(ideal), Math.Abs(actual));

    private static NumberConstraint? Number(JsonObject? constraints, string name)
    {
        if (constraints?[name] is not { } node)
        {
            return null;
        }

        if (node is JsonValue bare && bare.TryGetValue<double>(out var number))
        {
            return new NumberConstraint(null, null, null, number);
        }

        if (node is JsonObject o)
        {
            return new NumberConstraint(Value(o, "min"), Value(o, "max"), Value(o, "exact"), Value(o, "ideal"));
        }

        return null;

        static double? Value(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
    }

    private static StringConstraint? Strings(JsonObject? constraints, string name)
    {
        if (constraints?[name] is not { } node)
        {
            return null;
        }

        if (node is JsonObject o)
        {
            var (exact, ideal) = (List(o["exact"]), List(o["ideal"]));
            return exact is null && ideal is null ? null : new StringConstraint(exact, ideal);
        }

        return List(node) is { } bare ? new StringConstraint(null, bare) : null;

        static string[]? List(JsonNode? node) => node switch
        {
            JsonValue v when v.TryGetValue<string>(out var s) => [s],
            JsonArray a => [.. a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : v.ToJsonString())],
            _ => null,
        };
    }
}
