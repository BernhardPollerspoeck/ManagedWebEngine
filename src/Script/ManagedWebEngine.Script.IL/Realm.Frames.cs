using System.Runtime.CompilerServices;
using System.Text;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The URL and line offset of the code a frame runs (a script, a module, a function written in one). Code of eval, the Function
/// constructor and event handler content attributes is &lt;anonymous&gt; with the URL of the script that made it as its
/// <paramref name="Owner"/>: its errors are that script's (muted when it is of another origin, as V8's eval inherits it).
/// </summary>
internal sealed record ScriptOrigin(string Url, int LineOffset, string? Owner = null);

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
    /// <summary>The origin of eval, Function and event handler code made now: &lt;anonymous&gt;, owned by the code that makes it.</summary>
    public ScriptOrigin AnonymousOrigin() => new("<anonymous>", 0, Place()?.Url ?? _scriptUrl ?? _options.DocumentUrl);

    // One entry per call depth, so a call writes one array element (a single bounds check).
    private Frame[] _frames = new Frame[64];

    /// <summary>The code at the current depth: a function's origin, or (only for a top level) the script's or module's.</summary>
    public ScriptOrigin? CurrentOrigin => _depth < _frames.Length ? OriginAt(_depth) : null;

    /// <summary>The code of the current frame is at <paramref name="site"/> (<see cref="CallSite"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void At(long site) => _frames[_depth].Site = site;

    private ScriptOrigin? OriginAt(int depth) => _frames[depth].Function is { } function ? function.Origin : _frames[depth].Origin;

    /// <summary>
    /// Forgets the frame a job's first call takes (one above <paramref name="depth"/>, the job's base), so that
    /// <see cref="FirstCallUrl"/> names no script of an earlier job (#1613).
    /// </summary>
    private void ForgetFirstCall(int depth)
    {
        if (depth + 1 < _frames.Length)
        {
            _frames[depth + 1] = default;
        }
    }

    /// <summary>The URL of the script of a job's first call above <paramref name="depth"/> (a callback's function), null if none ran.</summary>
    private string? FirstCallUrl(int depth) => depth + 1 < _frames.Length && OriginAt(depth + 1) is { } origin ? origin.Owner ?? origin.Url : null;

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

    /// <summary>
    /// A proper tail call (#1587): <paramref name="function"/> takes over the current frame, at the same depth, so neither the
    /// stack nor the depth grows; the statement and time limits still count it as a call.
    /// </summary>
    public void ReplaceCall(ScriptFunctionObject function)
    {
        PushFrame(function, null);
        Tick();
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
    /// first, and the place of the error (<see cref="Place"/>), which decides the error's URL and so whether the error of a
    /// script of another origin is muted (DomBindings.ReportUncaught). Null while no script code runs.
    /// </summary>
    public (string Frames, string? Url, int Line, int Column)? CaptureStack()
    {
        var text = new StringBuilder();
        var count = 0;
        for (var depth = Math.Min(_depth, _frames.Length - 1); depth >= 0 && count < 10; depth--)
        {
            if (OriginAt(depth) is not { } origin)
            {
                continue;
            }

            var (line, column) = PositionAt(depth, origin);
            var location = $"{origin.Url}:{line}:{column}";
            var name = _frames[depth].Function?.Template.Name ?? string.Empty;
            text.Append("\n    at ").Append(name.Length > 0 ? $"{name} ({location})" : location);
            count++;
        }

        if (count == 0)
        {
            return null;
        }

        var place = Place();
        return (text.ToString(), place?.Url, place?.Line ?? 0, place?.Column ?? 0);
    }

    /// <summary>
    /// Where the running code is, for an error: the innermost frame of a script of the page or another site, at any depth, not
    /// of the engine's own binding scripts nor of eval, Function or handler code; without one, the script that made the
    /// innermost such code (its origin's owner, at no position). Null when neither runs.
    /// </summary>
    private (string Url, int Line, int Column)? Place()
    {
        string? owner = null;
        for (var depth = Math.Min(_depth, _frames.Length - 1); depth >= 0; depth--)
        {
            if (OriginAt(depth) is not { } origin || origin.Url.StartsWith("managedwebengine:", StringComparison.Ordinal))
            {
                continue;
            }

            if (origin.Owner is not null)
            {
                owner ??= origin.Owner;
                continue;
            }

            var (line, column) = PositionAt(depth, origin);
            return (origin.Url, line, column);
        }

        return owner is null ? null : (owner, 0, 0);
    }

    /// <summary>A frame's position in its resource: its last call site, or where its function starts if it made no call yet.</summary>
    private (int Line, int Column) PositionAt(int depth, ScriptOrigin origin)
    {
        var (line, column) = _frames[depth].Site != 0 ? CallSite.Split(_frames[depth].Site)
            : _frames[depth].Function?.Template.Node is Parser.Node node ? (node.Start.Line, node.Start.Column + 1) : (1, 1);
        return (line + origin.LineOffset, column);
    }
}
