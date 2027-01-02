using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Dom.Tests;

/// <summary>The engine side of mutation observers: which records each option combination gets, their order and content.</summary>
public sealed class MutationObserverTests
{
    private static readonly MutationObserverOptions None = new(false, false, false, false, false, false, null);

    [Fact]
    public void ChildList_reports_insertions_and_removals_of_the_target_only_without_subtree()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var div = document.CreateElement("div");
        body.AppendChild(div);
        var observer = Observe(body, None with { ChildList = true });

        var p = document.CreateElement("p");
        body.AppendChild(p);
        div.AppendChild(document.CreateElement("span"));
        p.SetAttribute("title", "x");
        body.RemoveChild(div);

        var records = observer.TakeRecords();
        Assert.Equal(["childList body +p - prev=div next=-", "childList body + -div prev=- next=p"], records.Select(Describe));
    }

    [Fact]
    public void Subtree_reports_changes_of_descendants_with_their_own_target()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var div = document.CreateElement("div");
        var text = document.CreateTextNode("a");
        div.AppendChild(text);
        body.AppendChild(div);
        var observer = Observe(body, new MutationObserverOptions(true, true, true, true, false, false, null));

        div.AppendChild(document.CreateElement("span"));
        div.SetAttribute("id", "d");
        text.Data = "b";

        Assert.Equal(["childList div +span - prev=#text next=-", "attributes div id old=null", "characterData #text old=null"],
            observer.TakeRecords().Select(Describe));
    }

    [Fact]
    public void Attributes_with_old_value_and_filter()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var p = document.CreateElement("p");
        p.SetAttribute("class", "a");
        body.AppendChild(p);
        var all = Observe(p, None with { Attributes = true });
        var withOld = Observe(p, None with { Attributes = true, AttributeOldValue = true });
        var filtered = Observe(p, None with { Attributes = true, AttributeOldValue = true, AttributeFilter = ["class"] });

        p.SetAttribute("class", "b");
        p.SetAttribute("title", "t");
        p.RemoveAttribute("class");
        p.SetAttributeNS("urn:x", "x:class", "n");

        Assert.Equal(["attributes p class old=null", "attributes p title old=null", "attributes p class old=null", "attributes p class ns=urn:x old=null"],
            all.TakeRecords().Select(Describe));
        Assert.Equal(["attributes p class old=a", "attributes p title old=null", "attributes p class old=b", "attributes p class ns=urn:x old=null"],
            withOld.TakeRecords().Select(Describe));
        // A filter names attributes without a namespace only.
        Assert.Equal(["attributes p class old=a", "attributes p class old=b"], filtered.TakeRecords().Select(Describe));
    }

    [Fact]
    public void CharacterData_with_and_without_old_value()
    {
        var document = TestDocuments.Create();
        var text = document.CreateTextNode("one");
        var plain = Observe(text, None with { CharacterData = true });
        var withOld = Observe(text, None with { CharacterData = true, CharacterDataOldValue = true });
        var attributesOnly = Observe(text, None with { Attributes = true });

        text.Data = "two";
        text.AppendData("!");

        Assert.Equal(["characterData #text old=null", "characterData #text old=null"], plain.TakeRecords().Select(Describe));
        Assert.Equal(["characterData #text old=one", "characterData #text old=two"], withOld.TakeRecords().Select(Describe));
        Assert.Empty(attributesOnly.TakeRecords());
    }

    [Fact]
    public void One_observer_on_target_and_ancestor_gets_one_record_with_the_old_value_if_any_registration_asked()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var p = document.CreateElement("p");
        body.AppendChild(p);
        var observer = Observe(p, None with { Attributes = true });
        observer.Observe(body, None with { Attributes = true, AttributeOldValue = true, Subtree = true });
        p.SetAttribute("title", "a");

        p.SetAttribute("title", "b");

        Assert.Equal(["attributes p title old=null", "attributes p title old=a"], observer.TakeRecords().Select(Describe));
    }

    [Fact]
    public void Observing_the_same_target_again_replaces_the_options()
    {
        var document = TestDocuments.Create();
        var div = document.CreateElement("div");
        var observer = Observe(div, None with { ChildList = true });
        observer.Observe(div, None with { Attributes = true });

        div.AppendChild(document.CreateElement("p"));
        div.SetAttribute("title", "x");

        Assert.Equal(["attributes div title old=null"], observer.TakeRecords().Select(Describe));
    }

    [Fact]
    public void Fragments_textContent_and_replaceChild_make_one_record_each()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var first = document.CreateElement("i");
        body.AppendChild(first);
        var fragment = document.CreateDocumentFragment();
        fragment.AppendChild(document.CreateElement("a"));
        fragment.AppendChild(document.CreateElement("b"));
        var observer = Observe(body, None with { ChildList = true });
        observer.Observe(fragment, None with { ChildList = true });

        body.AppendChild(fragment);
        body.ReplaceChild(document.CreateElement("em"), first);
        body.TextContent = "text";

        Assert.Equal(
        [
            "childList #document-fragment + -a,b prev=- next=-",
            "childList body +a,b - prev=i next=-",
            "childList body +em -i prev=- next=a",
            "childList body +#text -em,a,b prev=- next=-",
        ], observer.TakeRecords().Select(Describe));
    }

    [Fact]
    public void ReplaceAll_makes_one_record_for_the_children_it_removes_and_adds_and_none_for_an_empty_replacement()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        body.AppendChild(document.CreateElement("i"));
        body.AppendChild(document.CreateElement("u"));
        var fragment = document.CreateDocumentFragment();
        fragment.AppendChild(document.CreateElement("a"));
        fragment.AppendChild(document.CreateElement("b"));
        var observer = Observe(body, None with { ChildList = true });

        body.ReplaceAll(fragment);
        body.ReplaceAll(document.CreateElement("em"));
        body.ReplaceAll(null);
        body.ReplaceAll(null);

        Assert.Equal(
        [
            "childList body +a,b -i,u prev=- next=-",
            "childList body +em -a,b prev=- next=-",
            "childList body + -em prev=- next=-",
        ], observer.TakeRecords().Select(Describe));
        Assert.Null(body.FirstChild);
    }

    [Fact]
    public void ReplaceAll_with_a_child_of_the_node_moves_it_out_and_back()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var keep = document.CreateElement("i");
        body.AppendChild(document.CreateElement("u"));
        body.AppendChild(keep);

        body.ReplaceAll(keep);

        Assert.Same(keep, body.FirstChild);
        Assert.Same(keep, body.LastChild);
    }

    [Fact]
    public void EnsureCanReplaceAllWith_throws_HierarchyRequestError_for_an_ancestor_and_for_a_second_element_of_a_document()
    {
        var (document, root, _, body) = TestDocuments.CreateHtml();

        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => body.EnsureCanReplaceAllWith(root)).Name);
        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => document.EnsureCanReplaceAllWith(document.CreateElement("p"))).Name);
        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => document.EnsureCanReplaceAllWith(document.CreateTextNode("t"))).Name);
        document.EnsureCanReplaceAllWith(document.CreateDocumentFragment());
    }

    [Fact]
    public void Moving_a_node_reports_the_removal_from_the_old_parent_first()
    {
        var (document, _, head, body) = TestDocuments.CreateHtml();
        var p = document.CreateElement("p");
        head.AppendChild(p);
        var observer = Observe(document, None with { ChildList = true, Subtree = true });

        body.AppendChild(p);

        Assert.Equal(["childList head + -p prev=- next=-", "childList body +p - prev=- next=-"], observer.TakeRecords().Select(Describe));
    }

    [Fact]
    public void A_removed_subtree_stays_observed_until_the_observer_is_notified()
    {
        var (document, _, _, body) = TestDocuments.CreateHtml();
        var div = document.CreateElement("div");
        body.AppendChild(div);
        var observer = Observe(body, None with { Attributes = true, Subtree = true });

        body.RemoveChild(div);
        div.SetAttribute("title", "while transient");
        Assert.Equal(["attributes div title old=null"], observer.TakeRecordsForNotify().Select(Describe));

        div.SetAttribute("title", "after notify");
        Assert.False(observer.HasRecords);
    }

    [Fact]
    public void Disconnect_drops_records_and_registrations()
    {
        var document = TestDocuments.Create();
        var div = document.CreateElement("div");
        var observer = Observe(div, None with { Attributes = true });
        div.SetAttribute("a", "1");

        observer.Disconnect();
        div.SetAttribute("b", "2");

        Assert.Empty(observer.TakeRecords());
        Assert.False(document.HasMutationObservers);
    }

    [Fact]
    public void NotifyNeeded_is_called_once_until_the_observer_is_notified()
    {
        var document = TestDocuments.Create();
        var div = document.CreateElement("div");
        var calls = 0;
        var observer = new MutationObserver(_ => calls++);
        observer.Observe(div, None with { Attributes = true });

        div.SetAttribute("a", "1");
        div.SetAttribute("b", "2");
        _ = observer.TakeRecords();
        div.SetAttribute("c", "3");
        Assert.Equal(1, calls);

        Assert.Single(observer.TakeRecordsForNotify());
        div.SetAttribute("d", "4");
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Adopted_nodes_take_their_registrations_to_the_new_document()
    {
        var source = TestDocuments.Create();
        var (target, _, _, body) = TestDocuments.CreateHtml();
        var div = source.CreateElement("div");
        var observer = Observe(div, None with { Attributes = true });

        body.AppendChild(div);
        div.SetAttribute("title", "x");

        Assert.False(source.HasMutationObservers);
        Assert.True(target.HasMutationObservers);
        Assert.Equal(["attributes div title old=null"], observer.TakeRecords().Select(Describe));
    }

    private static MutationObserver Observe(Node target, MutationObserverOptions options)
    {
        var observer = new MutationObserver(_ => { });
        observer.Observe(target, options);
        return observer;
    }

    private static string Describe(MutationRecord record) => record.Type switch
    {
        "childList" =>
            $"childList {record.Target.NodeName.ToLowerInvariant()} +{Names(record.AddedNodes)} -{Names(record.RemovedNodes)} " +
            $"prev={record.PreviousSibling?.NodeName.ToLowerInvariant() ?? "-"} next={record.NextSibling?.NodeName.ToLowerInvariant() ?? "-"}",
        "attributes" =>
            $"attributes {record.Target.NodeName.ToLowerInvariant()} {record.AttributeName}" +
            $"{(record.AttributeNamespace is null ? "" : " ns=" + record.AttributeNamespace)} old={record.OldValue ?? "null"}",
        _ => $"characterData {record.Target.NodeName} old={record.OldValue ?? "null"}",
    };

    private static string Names(IReadOnlyList<Node> nodes) => string.Join(",", nodes.Select(node => node.NodeName.ToLowerInvariant()));
}
