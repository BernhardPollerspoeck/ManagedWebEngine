using AngleSharp.Html.Dom;
using AsDom = AngleSharp.Dom;

namespace ManagedWebEngine.Html.AngleSharp;

/// <summary>
/// The declarative shadow roots of one parse. A fragment parse with declarative shadow roots allowed attaches them while
/// converting (<see cref="FromTemplates"/>). AngleSharp's document parse attaches them itself and drops the template with
/// its <c>shadowrootdelegatesfocus</c>, <c>shadowrootclonable</c> and <c>shadowrootserializable</c>; the parse records
/// every template as it is created, and the detached ones are matched to their hosts by source position: each host, from
/// the last in the source to the first, takes the first detached template after its start tag that no later host took.
/// </summary>
internal sealed class DeclarativeShadowRoots
{
    private readonly List<AsDom.IElement> _templates = [];
    private Dictionary<AsDom.IElement, AsDom.IElement>? _byHost;

    /// <summary>A fragment parse: a template with a valid shadowrootmode attaches a shadow root to its parent.</summary>
    public bool FromTemplates { get; init; }

    /// <summary>AngleSharp's element-created hook: records the templates of the parse.</summary>
    public void Created(AsDom.IElement element)
    {
        if (element is IHtmlTemplateElement)
        {
            _templates.Add(element);
        }
    }

    /// <summary>Matches the detached templates to the hosts of AngleSharp's shadow roots, once the parse is done.</summary>
    public void Match(AsDom.INode root)
    {
        var hosts = new List<AsDom.IElement>();
        CollectHosts(root, hosts);
        if (hosts.Count == 0)
        {
            return;
        }

        var templates = _templates
            .Where(t => t.Parent is null && t.HasAttribute("shadowrootmode"))
            .OrderBy(Position)
            .ToList();
        _byHost = [];
        foreach (var host in hosts.OrderByDescending(Position))
        {
            var start = Position(host);
            var index = templates.FindIndex(t => Position(t) > start);
            if (index >= 0)
            {
                _byHost[host] = templates[index];
                templates.RemoveAt(index);
            }
        }
    }

    /// <summary>The template a shadow root of AngleSharp's document parse came from, null if none was matched.</summary>
    public AsDom.IElement? TemplateOf(AsDom.IElement host) =>
        _byHost is not null && _byHost.TryGetValue(host, out var template) ? template : null;

    private static int Position(AsDom.IElement element) => element.SourceReference?.Position.Position ?? -1;

    private static void CollectHosts(AsDom.INode node, List<AsDom.IElement> hosts)
    {
        foreach (var child in node.ChildNodes)
        {
            if (child is AsDom.IElement element)
            {
                if (element.ShadowRoot is { } shadow)
                {
                    hosts.Add(element);
                    CollectHosts(shadow, hosts);
                }

                if (element is IHtmlTemplateElement template)
                {
                    CollectHosts(template.Content, hosts);
                }
            }

            CollectHosts(child, hosts);
        }
    }
}
