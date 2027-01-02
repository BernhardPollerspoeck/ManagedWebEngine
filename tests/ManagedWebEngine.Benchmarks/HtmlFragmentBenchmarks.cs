using System.Text;
using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// The HTML parse behind DOMParser and innerHTML (#1613), as the engine's script host does it (<c>ScriptRunner</c>): a generated
/// markup of 100 cards with style attributes, parsed as a whole document (DOMParser's parseFromString, ParseHtmlUnsafe) and as a
/// fragment in the context of a div whose children it replaces (innerHTML). Without a script engine: both engines call the
/// same host.
/// </summary>
[MemoryDiagnoser]
public class HtmlFragmentBenchmarks
{
    private readonly AngleSharpHtmlParser _html = new();
    private string _markup = "";
    private byte[] _document = [];
    private HtmlParseOptions _options;
    private Element _host = null!;

    [Params("DOMParser", "innerHTML")]
    public string Api { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        var markup = new StringBuilder();
        for (var i = 0; i < 100; i++)
        {
            markup.Append("<div class=\"card\" style=\"--i: ").Append(i).Append("\"><h3>Card ").Append(i).Append("</h3><p>Some <b>text</b> and a <a href=\"/c/")
                .Append(i).Append("\">link</a></p></div>");
        }

        _markup = markup.ToString();
        _document = Encoding.UTF8.GetBytes("<!DOCTYPE html><body>" + _markup);
        var url = Url.TryParse("https://bench.test/", null, out var parsed) ? parsed! : throw new InvalidOperationException();
        _options = new HtmlParseOptions(url);
        var document = _html.ParseDocument("<!DOCTYPE html><body><div></div>"u8, _options).Document;
        _host = (Element)document.Body!.FirstChild!;
    }

    [Benchmark]
    public int Parse()
    {
        if (Api == "DOMParser")
        {
            return _html.ParseDocument(_document, _options).Document.Body!.ChildNodes.Count;
        }

        while (_host.FirstChild is { } child)
        {
            _host.RemoveChild(child);
        }

        var nodes = _html.ParseFragment(_markup, _host, _options);
        foreach (var node in nodes)
        {
            _host.AppendChild(node);
        }

        return nodes.Count;
    }
}
