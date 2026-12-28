using System.Runtime.CompilerServices;
using System.Text;

namespace ManagedWebEngine.Script.IL;

/// <summary>The URL and line offset of the code a frame runs (a script, a module, a function written in one).</summary>
internal sealed record ScriptOrigin(string Url, int LineOffset);

/// <summary>
/// A position in a script's text as one number: the line (1-based, without the script's line offset) in the upper 32 bits, the
/// column (1-based) in the lower, so the compiled code writes it without a reference store (no GC write barrier per call).
/// </summary>
internal static class CallSite
{
    public static long Of(int line, int column) => ((long)line << 32) | (uint)column;

    public static (int Line, int Column) Split(long site) => ((int)(site >> 32), (int)site);
}

/// <summary>
/// The frames of Error.prototype.stack (#1497), with or without a debugger: per call depth the function that runs (null for
/// the top level of a script or module, which has its origin instead) and the call site it is at, written by the compiled code
/// before every call and construct (and, with a debugger, before every statement).
/// </summary>
internal sealed partial class Realm
{
    // One entry per call depth, so a call writes one array element (a single bounds check).
    private Frame[] _frames = new Frame[64];

    /// <summary>The code at the current depth: a function's origin, or (only for a top level) the script's or module's.</summary>
    public ScriptOrigin? CurrentOrigin => _depth < _frames.Length ? OriginAt(_depth) : null;

    /// <summary>The code of the current frame is at <paramref name="site"/> (<see cref="CallSite"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void At(long site) => _frames[_depth].Site = site;

    private ScriptOrigin? OriginAt(int depth) => _frames[depth].Function is { } function ? function.Origin : _frames[depth].Origin;

    /// <summary>A new frame at the current depth (EnterCall raised it): its function, or for a top level its origin.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PushFrame(ScriptFunctionObject? function, ScriptOrigin? origin)
    {
        if ((uint)_depth >= (uint)_frames.Length)
        {
            GrowFrames();
        }

        // A function's origin is read through the function, so only a top level writes its own.
        ref var frame = ref _frames[_depth];
        frame.Function = function;
        frame.Site = 0;
        if (function is null)
        {
            frame.Origin = origin;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowFrames() => Array.Resize(ref _frames, Math.Max(_frames.Length * 2, _depth + 1));

    private struct Frame
    {
        public ScriptFunctionObject? Function;
        public ScriptOrigin? Origin;
        public long Site;
    }

    /// <summary>
    /// The frames as V8 writes them ("\n    at name (url:line:column)", at most ten, V8's default stack trace limit), innermost
    /// first, and the place of the error: the innermost frame of a script of the page or another site, not of the engine's own
    /// binding scripts nor of eval or Function code (they belong to the script that runs them). The place decides the error's
    /// URL, and so whether the error of a script of another origin is muted (DomBindings.ReportUncaught). Null while no script
    /// code runs.
    /// </summary>
    public (string Frames, string? Url, int Line, int Column)? CaptureStack()
    {
        var text = new StringBuilder();
        (string Url, int Line, int Column)? place = null;
        var count = 0;
        for (var depth = Math.Min(_depth, _frames.Length - 1); depth >= 0 && count < 10; depth--)
        {
            var function = _frames[depth].Function;
            if (OriginAt(depth) is not { } origin)
            {
                continue;
            }

            // A frame that has made no call yet is where its function starts.
            var (line, column) = _frames[depth].Site != 0 ? CallSite.Split(_frames[depth].Site)
                : function?.Template.Node is Parser.Node node ? (node.Start.Line, node.Start.Column + 1) : (1, 1);
            line += origin.LineOffset;
            var location = $"{origin.Url}:{line}:{column}";
            var name = function?.Template.Name ?? string.Empty;
            text.Append("\n    at ").Append(name.Length > 0 ? $"{name} ({location})" : location);
            if (place is null && !ReferenceEquals(origin, AnonymousOrigin) && !origin.Url.StartsWith("managedwebengine:", StringComparison.Ordinal))
            {
                place = (origin.Url, line, column);
            }

            count++;
        }

        return count == 0 ? null : (text.ToString(), place?.Url, place?.Line ?? 0, place?.Column ?? 0);
    }
}
