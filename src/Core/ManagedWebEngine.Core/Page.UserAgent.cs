using ManagedWebEngine.Host;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Security;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page's identity (#1274): the own one, or the masked (Firefox) one while the top-level document belongs to a site of
/// the host's mask list or while the page is the mask test page. Every request of the page (subresources, iframes, fetch,
/// WebSockets, workers, media; third-party hosts too) and <c>navigator</c> take it from here; a top-level navigation (and
/// each of its redirect hops) is decided by its target's site.
/// </summary>
internal sealed partial class Page
{
    private HashSet<string> _maskSites = new(StringComparer.Ordinal);
    private bool _maskTest;
    private string? _topSite;
    private string? _activeMaskSite;
    private UserAgentIdentity? _ownIdentity;
    private UserAgentIdentity? _maskedIdentity;

    public UserAgentIdentity OwnIdentity => _ownIdentity ??= UserAgents.Own(Services.UserAgent);

    public UserAgentIdentity MaskedIdentity => _maskedIdentity ??= UserAgents.Masked(Services.UserAgent);

    /// <summary>The languages of the page's users (#1295): <c>navigator.languages</c> and, formatted, the <c>Accept-Language</c> header.</summary>
    public IReadOnlyList<string> Languages => _languages ??= UserAgents.Languages(Services.UserAgent);

    private IReadOnlyList<string>? _languages;

    /// <summary>The <c>Accept-Language</c> value of the page's requests: Chrome's format, Firefox's while masked.</summary>
    public string AcceptLanguage => UserAgents.AcceptLanguage(Languages, IsMasked);

    /// <summary>The <c>Accept-Language</c> value of a top-level navigation request to <paramref name="url"/>: by the site of the target.</summary>
    public string AcceptLanguageForNavigation(Url url) => UserAgents.AcceptLanguage(Languages, MaskedForNavigation(url));

    /// <summary>True while the page's requests carry the masked identity.</summary>
    public bool IsMasked => _maskTest || (_topSite is not null && _maskSites.Contains(_topSite));

    /// <summary>The identity of the page's requests and of its documents' <c>navigator</c>.</summary>
    public UserAgentIdentity Identity => IsMasked ? MaskedIdentity : OwnIdentity;

    /// <summary>The identity of a top-level navigation request to <paramref name="url"/>: by the site of the target.</summary>
    public UserAgentIdentity IdentityForNavigation(Url url) => MaskedForNavigation(url) ? MaskedIdentity : OwnIdentity;

    private bool MaskedForNavigation(Url url) => _maskTest || (Sites.SiteOf(url) is { } site && _maskSites.Contains(site));

    /// <summary>
    /// The host's complete mask list. A page that shows the mask warning page for a site that is now on the list loads the
    /// warning page's URL masked; a masked page whose site left the list ends its mask.
    /// </summary>
    public void SetUserAgentMasks(IEnumerable<string> sites)
    {
        _maskSites = new HashSet<string>(sites.Select(site => site.Trim().TrimEnd('.').ToLowerInvariant()).Where(site => site.Length > 0),
            StringComparer.Ordinal);
        if (_top.UserAgentMaskWarning is { } warning && _maskSites.Contains(warning.Site))
        {
            _top.LoadUserAgentMaskWarningUrl();
            return;
        }

        UpdateMask(committed: false);
    }

    /// <summary>The split view's test page: masked for all its requests, without any of the mask events.</summary>
    public void SetUserAgentMaskTest(bool enabled)
    {
        _maskTest = enabled;
        if (enabled)
        {
            _activeMaskSite = null;
        }
        else
        {
            UpdateMask(committed: false);
        }
    }

    /// <summary>The top-level frame committed a document of <paramref name="url"/>: the page's identity follows its site.</summary>
    internal void TopDocumentCommitted(Url url)
    {
        // A new top-level document starts with nothing blocked (mail mode, #1457).
        ResetBlockedContent();
        _topSite = Sites.SiteOf(url);
        UpdateMask(committed: true);
    }

    /// <summary>Shows the mask warning page in the top-level frame for the current document (in place).</summary>
    public void ShowUserAgentMaskWarning() => _top.ShowUserAgentMaskWarning();

    /// <summary>The buttons of the mask warning page: "Continue as Firefox" asks the host, "Cancel" loads the URL again unmasked.</summary>
    private void UserAgentMaskWarningAction(BrowsingContext context, string site, bool accept)
    {
        if (accept)
        {
            Publish(new UserAgentMaskRequested(_id, site, OwnIdentity.UserAgent, MaskedIdentity.UserAgent));
        }
        else
        {
            context.LoadUserAgentMaskWarningUrl();
        }
    }

    // Active on every commit of a listed site's document (and when the shown document's site enters the list), Ended once
    // the page leaves the masked site or the site leaves the list. The test page reports nothing.
    private void UpdateMask(bool committed)
    {
        if (_maskTest)
        {
            return;
        }

        var masked = _topSite is not null && _maskSites.Contains(_topSite) ? _topSite : null;
        if (_activeMaskSite is { } ended && ended != masked)
        {
            _activeMaskSite = null;
            Publish(new UserAgentMaskEnded(_id, ended));
        }

        if (masked is not null && (committed || _activeMaskSite != masked))
        {
            _activeMaskSite = masked;
            Publish(new UserAgentMaskActive(_id, masked, MaskedIdentity.UserAgent));
        }
    }
}
