using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Dom.Tests;

internal static class TestDocuments
{
    public static Document Create()
    {
        Url.TryParse("https://example.test/", null, out var url);
        return new Document(url!);
    }

    // <html><head></head><body></body></html>
    public static (Document Document, Element Html, Element Head, Element Body) CreateHtml()
    {
        var document = Create();
        var html = document.CreateElement("html");
        var head = document.CreateElement("head");
        var body = document.CreateElement("body");
        document.AppendChild(html);
        html.AppendChild(head);
        html.AppendChild(body);
        return (document, html, head, body);
    }

    public static List<Node> Children(Node parent)
    {
        var result = new List<Node>();
        foreach (var child in parent.ChildNodes)
        {
            result.Add(child);
        }

        return result;
    }
}

internal sealed class RecordingListener : IDomMutationListener
{
    public List<string> Events { get; } = [];

    public void ChildrenChanged(Node parent, Node? addedOrNull, Node? removedOrNull, Node? previousSibling, Node? nextSibling) =>
        Events.Add($"children {parent.NodeName} +{addedOrNull?.NodeName ?? "-"} -{removedOrNull?.NodeName ?? "-"} prev={previousSibling?.NodeName ?? "-"} next={nextSibling?.NodeName ?? "-"}");

    public void AttributeChanged(Element element, string? namespaceUri, string localName, string? oldValue) =>
        Events.Add($"attribute {element.LocalName} {localName} old={oldValue ?? "null"}");

    public void CharacterDataChanged(CharacterData node, string oldValue) =>
        Events.Add($"data {node.NodeName} old={oldValue}");
}
