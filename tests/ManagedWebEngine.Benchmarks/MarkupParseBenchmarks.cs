using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// DOMParser and innerHTML (#1621): the parses the script host makes for them, on a TodoMVC item as Speedometer's
/// Adding100Items parses it, and on a list of 100 of them. Time and allocations per parse.
/// </summary>
[MemoryDiagnoser]
public class MarkupParseBenchmarks
{
    private const string Item = """<li data-id="1"><div class="view"><input class="toggle" type="checkbox"><label>Something to do 1</label><button class="destroy"></button></div><input class="edit" value="Something to do 1"></li>""";

    private static readonly string List = "<ul class=\"todo-list\">" + string.Concat(Enumerable.Repeat(Item, 100)) + "</ul>";

    private readonly IHtmlParser _parser = new AngleSharpHtmlParser();
    private Document _document = null!;
    private Element _context = null!;
    private HtmlParseOptions _options;

    [GlobalSetup]
    public void Setup()
    {
        Url.TryParse("about:blank", null, out var blank);
        _options = new HtmlParseOptions(blank!) { ScriptsAlreadyStarted = true };
        _document = _parser.ParseDocument("<!DOCTYPE html><body><ul></ul></body>", _options).Document;
        _context = _document.Body!.FirstChild as Element ?? _document.Body!;
    }

    [Benchmark]
    public Document DomParserItem() => _parser.ParseDocument(Item, _options).Document;

    [Benchmark]
    public Document DomParserList() => _parser.ParseDocument(List, _options).Document;

    [Benchmark]
    public DocumentFragment InnerHtmlItem() => Fragment(Item);

    [Benchmark]
    public DocumentFragment InnerHtmlList() => Fragment(List);

    private DocumentFragment Fragment(string markup)
    {
        var fragment = _document.CreateDocumentFragment();
        _parser.ParseFragment(markup, _context, fragment, _options);
        return fragment;
    }
}
