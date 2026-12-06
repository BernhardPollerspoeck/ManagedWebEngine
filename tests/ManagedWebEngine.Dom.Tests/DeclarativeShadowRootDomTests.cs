using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Dom.Tests;

/// <summary>Declarative shadow roots in the DOM (#1305): attachShadow after a declarative root, and cloning clonable roots.</summary>
public sealed class DeclarativeShadowRootDomTests
{
    private static Document NewDocument() =>
        new(Url.TryParse("https://example.test/", null, out var url) ? url! : throw new InvalidOperationException());

    [Fact]
    public void AttachShadow_after_a_declarative_root_of_the_same_mode_empties_and_returns_it()
    {
        var document = NewDocument();
        var host = document.CreateElement("x-card");
        var root = host.AttachDeclarativeShadow(ShadowRootMode.Open, delegatesFocus: false, clonable: false, serializable: true)!;
        root.AppendChild(document.CreateElement("b"));
        Assert.True(root.AvailableToElementInternals);

        Assert.Null(host.AttachDeclarativeShadow(ShadowRootMode.Open, false, false, false));
        var closed = Assert.Throws<DomException>(() => host.AttachShadow(ShadowRootMode.Closed));
        Assert.Equal("NotSupportedError", closed.Name);
        var again = host.AttachShadow(ShadowRootMode.Open);

        Assert.Same(root, again);
        Assert.Null(again.FirstChild);
        Assert.False(again.IsDeclarative);
        Assert.True(again.Serializable);
        Assert.Throws<DomException>(() => host.AttachShadow(ShadowRootMode.Open));
        Assert.Null(document.CreateElement("ul").AttachDeclarativeShadow(ShadowRootMode.Open, false, false, false));
    }

    [Fact]
    public void CloneNode_clones_clonable_shadow_roots_with_their_children_but_not_others()
    {
        var document = NewDocument();
        var host = document.CreateElement("div");
        var root = host.AttachShadow(ShadowRootMode.Closed, delegatesFocus: true, clonable: true, serializable: true);
        root.AppendChild(document.CreateElement("slot")).AppendChild(document.CreateTextNode("fallback"));
        var plain = document.CreateElement("span");
        plain.AttachShadow(ShadowRootMode.Open).AppendChild(document.CreateTextNode("x"));

        var copy = (Element)host.CloneNode(deep: false);
        var plainCopy = (Element)plain.CloneNode(deep: true);

        Assert.NotSame(root, copy.ShadowRoot);
        Assert.Equal(ShadowRootMode.Closed, copy.ShadowRoot!.Mode);
        Assert.True(copy.ShadowRoot.DelegatesFocus);
        Assert.True(copy.ShadowRoot.Clonable);
        Assert.True(copy.ShadowRoot.Serializable);
        Assert.Equal("fallback", copy.ShadowRoot.TextContent);
        Assert.Null(plainCopy.ShadowRoot);
    }
}
