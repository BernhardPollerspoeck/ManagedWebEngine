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
    private ScriptFunctionObject?[] _frameFunctions = new ScriptFunctionObject?[64];
    private ScriptOrigin?[] _frameOrigins = new ScriptOrigin?[64];
    private long[] _frameSites = new long[64];

    /// <summary>The code at the current depth: a function's origin, or (only for a top level) the script's or module's.</summary>
    public ScriptOrigin? CurrentOrigin => _depth < _frameFunctions.Length ? OriginAt(_depth) : null;

    /// <summary>The code of the current frame is at <paramref name="site"/> (<see cref="CallSite"/>).</summary>
    public void At(long site) => _frameSites[_depth] = site;

    private ScriptOrigin? OriginAt(int depth) => _frameFunctions[depth] is { } function ? function.Origin : _frameOrigins[depth];

    /// <summary>A new frame at the current depth (EnterCall raised it): its function, or for a top level its origin.</summary>
    private void PushFrame(ScriptFunctionObject? function, ScriptOrigin? origin)
    {
        if (_depth >= _frameFunctions.Length)
        {
            var size = _frameFunctions.Length * 2;
            Array.Resize(ref _frameFunctions, size);
            Array.Resize(ref _frameOrigins, size);
            Array.Resize(ref _frameSites, size);
        }

        // A function's origin is read through the function, so only a top level writes its own.
        _frameFunctions[_depth] = function;
        _frameSites[_depth] = 0;
        if (function is null)
        {
            _frameOrigins[_depth] = origin;
        }
    }

    /// <summary>
    /// The frames as V8 writes them ("\n    at name (url:line:column)", at most ten, V8's default stack trace limit), innermost
    /// first, and where the innermost one is; null while no script code runs.
    /// </summary>
    public (string Frames, string Url, int Line, int Column)? CaptureStack()
    {
        var text = new StringBuilder();
        (string Url, int Line, int Column)? top = null;
        var count = 0;
        for (var depth = Math.Min(_depth, _frameFunctions.Length - 1); depth >= 0 && count < 10; depth--)
        {
            var function = _frameFunctions[depth];
            if (OriginAt(depth) is not { } origin)
            {
                continue;
            }

            // A frame that has made no call yet is where its function starts.
            var (line, column) = _frameSites[depth] != 0 ? CallSite.Split(_frameSites[depth])
                : function?.Template.Node is Parser.Node node ? (node.Start.Line, node.Start.Column + 1) : (1, 1);
            line += origin.LineOffset;
            var location = $"{origin.Url}:{line}:{column}";
            var name = function?.Template.Name ?? string.Empty;
            text.Append("\n    at ").Append(name.Length > 0 ? $"{name} ({location})" : location);
            top ??= (origin.Url, line, column);
            count++;
        }

        return top is { } where ? (text.ToString(), where.Url, where.Line, where.Column) : null;
    }
}
