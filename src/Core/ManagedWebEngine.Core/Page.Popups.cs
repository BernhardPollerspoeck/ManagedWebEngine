using System.Diagnostics;
using System.Globalization;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// New windows (#1270): the page's own window (its name and opener), transient user activation, and the choice of the window a
/// link, a form or <c>window.open</c> targets (HTML, "the rules for choosing a navigable"). The engine opens no window itself:
/// a new one is a <see cref="NewWindowRequested"/> the host answers; a named one of another page is navigated through its host.
/// </summary>
internal sealed partial class Page
{
    /// <summary>How long a click or key press counts as transient user activation (Chrome: 5 s).</summary>
    internal static readonly TimeSpan ActivationDuration = TimeSpan.FromSeconds(5);

    private long _activation = long.MinValue;
    private BrowsingContext? _activatedContext;

    /// <summary>The page's top-level window (set by the engine when it creates the page).</summary>
    internal WindowHandle Window { get; set; } = new();

    /// <summary>The engine's windows (set by the engine when it creates the page).</summary>
    internal Windows Windows { get; set; } = new(true);

    /// <summary>A trusted mouse press, key press or accessibility click: the page has transient activation for a while.</summary>
    /// <param name="context">The context the input went to: only it, its ancestors and its same-origin descendants count as
    /// activated for <see cref="ConsumeActivation(BrowsingContext)"/> (HTML, "activation notification").</param>
    internal void Activate(BrowsingContext context)
    {
        _activation = Stopwatch.GetTimestamp();
        _activatedContext = context;
    }

    /// <summary>Whether the page has transient activation now, without taking it (navigator.clipboard, #1423).</summary>
    internal bool HasTransientActivation =>
        _activation != long.MinValue && Stopwatch.GetElapsedTime(_activation) < ActivationDuration;

    /// <summary>Takes the transient activation (a popup consumes it, as in Chrome); false when there was none.</summary>
    internal bool ConsumeActivation()
    {
        var active = _activation != long.MinValue && Stopwatch.GetElapsedTime(_activation) < ActivationDuration;
        _activation = long.MinValue;
        return active;
    }

    /// <summary>
    /// Takes the transient activation of <paramref name="context"/> (#1426: WebAuthn create in a cross-origin iframe): true only
    /// when the last activating input went to the context itself or into one of its descendants, or to an ancestor of the same
    /// origin, within <see cref="ActivationDuration"/>, so a click in the embedding page does not activate a cross-origin frame,
    /// as in Chrome. Consuming ends the activation for the whole page (HTML, "consume user activation"); without one nothing is
    /// taken.
    /// </summary>
    internal bool ConsumeActivation(BrowsingContext context)
    {
        if (_activation == long.MinValue || Stopwatch.GetElapsedTime(_activation) >= ActivationDuration || _activatedContext is not { } activated
            || !(IsSelfOrAncestor(context, activated) || (IsSelfOrAncestor(activated, context) && context.Document is { } document
                && activated.Document is { } activatedDocument && document.Origin.IsSameOrigin(activatedDocument.Origin))))
        {
            return false;
        }

        _activation = long.MinValue;
        return true;
    }

    private static bool IsSelfOrAncestor(BrowsingContext ancestor, BrowsingContext context)
    {
        for (BrowsingContext? each = context; each is not null; each = each.Parent)
        {
            if (each == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Opens <paramref name="url"/> in the window named <paramref name="target"/> (not <c>_self</c>, <c>_parent</c> or
    /// <c>_top</c>, which the callers handle in their context): an open window of that name is navigated, else a new window is
    /// asked for, which needs transient activation. Returns the window, or null when it was blocked or opened with noopener.
    /// </summary>
    internal WindowHandle? OpenWindow(string url, string target, bool noOpener, WindowFeatures features, string source,
        string? method = null, byte[]? body = null, string? contentType = null)
    {
        var blank = target.Equals("_blank", StringComparison.OrdinalIgnoreCase);
        if (!blank && Windows.Find(target) is { } named)
        {
            named.Navigate(url, method, body, contentType);
            return named;
        }

        if (!ConsumeActivation())
        {
            // Chrome's popup blocker: no window, a warning in the console.
            Publish(new ConsoleMessage(_id, ConsoleLevel.Warn,
                $"Blocked opening '{url}' in a new window because the request was made without a user gesture (popup blocked).", source, 0));
            return null;
        }

        noOpener |= !Windows.Openers;
        var handle = new WindowHandle { Name = blank ? string.Empty : target, Opener = noOpener ? null : Window, OpenedByScript = true };
        var request = Windows.Wait(_id, handle);
        Publish(new NewWindowRequested(_id, request, url, handle.Name, features, noOpener, true,
            method is null || method.Equals("GET", StringComparison.OrdinalIgnoreCase) ? null : method, body, contentType));
        return noOpener ? null : handle;
    }

    /// <summary>
    /// The features string of <c>window.open</c> (HTML, "tokenize the features"): left/x, top/y, width/innerWidth,
    /// height/innerHeight as integers, popup, and whether noopener or noreferrer is set.
    /// </summary>
    internal static (WindowFeatures Features, bool NoOpener) ParseFeatures(string features)
    {
        int? left = null, top = null, width = null, height = null;
        bool popup = false, noOpener = false;
        foreach (var token in features.Split([',', ' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = token.IndexOf('=');
            var name = (separator < 0 ? token : token[..separator]).Trim().ToLowerInvariant();
            var value = separator < 0 ? string.Empty : token[(separator + 1)..].Trim();
            var number = ParseLeadingInteger(value);
            var flag = separator < 0 || value.Equals("yes", StringComparison.OrdinalIgnoreCase)
                || value.Equals("true", StringComparison.OrdinalIgnoreCase) || number is not (null or 0);
            switch (name)
            {
                case "left" or "screenx":
                    left = number;
                    break;
                case "top" or "screeny":
                    top = number;
                    break;
                case "width" or "innerwidth":
                    width = number is { } w ? Math.Max(100, w) : null;
                    break;
                case "height" or "innerheight":
                    height = number is { } h ? Math.Max(100, h) : null;
                    break;
                case "popup":
                    popup = flag;
                    break;
                case "noopener" or "noreferrer":
                    noOpener |= flag;
                    break;
            }
        }

        popup |= left is not null || top is not null || width is not null || height is not null;
        return (new WindowFeatures(left, top, width, height, popup), noOpener);
    }

    private static int? ParseLeadingInteger(string value)
    {
        var end = 0;
        while (end < value.Length && (char.IsAsciiDigit(value[end]) || (end == 0 && value[end] is '-' or '+')))
        {
            end++;
        }

        return int.TryParse(value.AsSpan(0, end), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;
    }
}
