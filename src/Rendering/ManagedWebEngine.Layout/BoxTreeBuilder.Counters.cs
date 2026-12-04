using System.Globalization;
using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Layout;

// CSS counters (CSS Lists 3, §4), quotes (CSS Generated Content 3, §2) and list markers (#1237). The box tree is built in
// document order, so the counters are kept while it is built: every counter has the node whose end ends its scope (the
// parent of the element that instantiated it), and leaving that node drops it.
public sealed partial class BoxTreeBuilder
{
    private const string ListItemCounter = "list-item";

    private readonly Dictionary<string, List<Counter>> _counters = new(StringComparer.Ordinal);
    private readonly List<Counter> _counterStack = [];
    private int _quoteDepth;

    private sealed class Counter(string name, int value, Node scope, bool reversed)
    {
        public string Name { get; } = name;
        public int Value { get; set; } = value;
        public Node Scope { get; } = scope;
        public bool Reversed { get; set; } = reversed;
    }

    private void ResetCounters()
    {
        _counters.Clear();
        _counterStack.Clear();
        _quoteDepth = 0;
    }

    // An element's (or, with element null, a pseudo-element's) counter-reset, counter-increment (with the implicit list-item
    // increment of a list item, §4.6) and counter-set, in this order (§4.5). Scope is the parent of the element.
    private void EnterCounters(Element? element, ComputedStyle style, Node scope)
    {
        foreach (var reset in style.CounterReset)
        {
            var value = reset.Value ?? (element is not null ? ReversedStart(element, reset.Name) : 0);
            Instantiate(reset.Name, value, scope, reset.Reversed);
        }

        var listItemIncremented = false;
        foreach (var increment in style.CounterIncrement)
        {
            listItemIncremented |= increment.Name == ListItemCounter;
            var counter = Find(increment.Name, scope);
            counter.Value = Saturate((long)counter.Value + (increment.Value ?? 1));
        }

        if (element is not null && style.Display.ListItem && !listItemIncremented)
        {
            // A reversed list counts down.
            var counter = Find(ListItemCounter, scope);
            counter.Value = Saturate((long)counter.Value + (counter.Reversed ? -1 : 1));
        }

        foreach (var set in style.CounterSet)
        {
            Find(set.Name, scope).Value = set.Value ?? 0;
        }
    }

    // The end of an element: the counters its flat-tree children and pseudo-elements instantiated go out of scope. They are
    // normally on top of the stack; one left below by an element built out of tree order is found as well.
    private void LeaveCounters(Element element)
    {
        for (var i = _counterStack.Count - 1; i >= 0; i--)
        {
            var counter = _counterStack[i];
            if (counter.Scope != element)
            {
                continue;
            }

            _counterStack.RemoveAt(i);
            _counters[counter.Name].Remove(counter);
        }
    }

    // A new counter; one of the same name instantiated by a preceding sibling is replaced (§4.5).
    private Counter Instantiate(string name, int value, Node scope, bool reversed)
    {
        if (!_counters.TryGetValue(name, out var list))
        {
            _counters[name] = list = [];
        }

        if (list.Count > 0 && list[^1].Scope == scope)
        {
            list[^1].Value = value;
            list[^1].Reversed = reversed;
            return list[^1];
        }

        var counter = new Counter(name, value, scope, reversed);
        list.Add(counter);
        _counterStack.Add(counter);
        return counter;
    }

    // The innermost counter of the name; a counter that is not in scope is instantiated on the element with 0 (§4.5).
    private Counter Find(string name, Node scope) =>
        _counters.TryGetValue(name, out var list) && list.Count > 0 ? list[^1] : Instantiate(name, 0, scope, false);

    // The initial value of reversed(name) without a value: the first increment shows the number of incrementing elements
    // in the scope. A nested reset of the same name starts its own scope and is not counted.
    private static int ReversedStart(Element element, string name)
    {
        long sum = 0;
        int? first = null;
        void Visit(Element current, bool self)
        {
            var style = ElementStyle.Of(current)?.Style;
            if (style is null || style.Display.Outside == DisplayOutside.None || (!self && style.CounterReset.Any(r => r.Name == name)))
            {
                return;
            }

            var explicitIncrements = style.CounterIncrement.Where(c => c.Name == name).ToList();
            var step = explicitIncrements.Count > 0 ? explicitIncrements.Sum(c => (long)(c.Value ?? 1))
                : name == ListItemCounter && style.Display.ListItem ? -1 : 0;
            if (step != 0)
            {
                sum += step;
                first ??= (int)Math.Clamp(step, int.MinValue, int.MaxValue);
            }

            foreach (var child in current.FlatTreeChildren)
            {
                if (child is Element childElement)
                {
                    Visit(childElement, false);
                }
            }
        }

        Visit(element, true);
        return Saturate(-sum - (first ?? 0));
    }

    private static int Saturate(long value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    // The text of a content value: strings, counters and quotes (the quote depth runs through the whole document).
    private string ResolveContent(Element element, ComputedStyle style, IReadOnlyList<ContentItem> items)
    {
        var text = new StringBuilder();
        foreach (var item in items)
        {
            switch (item)
            {
                case ContentString content:
                    text.Append(content.Text);
                    break;
                case CounterContent { Separator: null } counter:
                    text.Append(FormatCounter(Find(counter.Name, element).Value, counter.Style));
                    break;
                case CounterContent counters:
                    Find(counters.Name, element);
                    text.AppendJoin(counters.Separator, _counters[counters.Name].Select(c => FormatCounter(c.Value, counters.Style)));
                    break;
                case QuoteContent { Kind: QuoteKind.Open }:
                    text.Append(Quote(element, style, open: true));
                    _quoteDepth++;
                    break;
                case QuoteContent { Kind: QuoteKind.Close }:
                    if (_quoteDepth > 0)
                    {
                        _quoteDepth--;
                        text.Append(Quote(element, style, open: false));
                    }

                    break;
                case QuoteContent { Kind: QuoteKind.NoOpen }:
                    _quoteDepth++;
                    break;
                case QuoteContent { Kind: QuoteKind.NoClose }:
                    _quoteDepth = Math.Max(0, _quoteDepth - 1);
                    break;
            }
        }

        return text.ToString();
    }

    // The quote of the current depth; deeper than the pairs given, the last pair repeats.
    private string Quote(Element element, ComputedStyle style, bool open)
    {
        var quotes = style.Quotes ?? AutoQuotes(element);
        if (quotes.Count < 2)
        {
            return string.Empty;
        }

        var pair = Math.Min(_quoteDepth, quotes.Count / 2 - 1);
        return quotes[pair * 2 + (open ? 0 : 1)];
    }

    // quotes: auto, the typographic quotes of the content language (the nearest lang attribute); English without one.
    internal static IReadOnlyList<string> AutoQuotes(Element element)
    {
        string? language = null;
        for (Element? current = element; current is not null && language is null; current = current.ParentElement)
        {
            language = current.GetAttribute(AttributeNames.Lang);
        }

        var tag = (language ?? string.Empty).Trim().ToLowerInvariant();
        if (tag.StartsWith("de-ch", StringComparison.Ordinal))
        {
            return ["«", "»", "‹", "›"];
        }

        return (tag.Split('-')[0]) switch
        {
            "de" or "cs" or "sk" or "lt" => ["„", "“", "‚", "‘"],
            "fr" => ["« ", " »", "« ", " »"],
            "es" or "it" or "pt" or "ca" => ["«", "»", "“", "”"],
            "ru" or "uk" or "be" => ["«", "»", "„", "“"],
            "pl" or "hu" or "ro" => ["„", "”", "«", "»"],
            "sv" or "fi" => ["”", "”", "’", "’"],
            "ja" => ["「", "」", "『", "』"],
            _ => ["“", "”", "‘", "’"],
        };
    }

    // A counter value in a list style the engine knows; the alphabetic styles below 1 and roman outside 1 to 3999 fall
    // back to decimal (CSS Counter Styles 3, §6).
    internal static string FormatCounter(int value, ListStyleType type)
    {
        switch (type)
        {
            case ListStyleType.None:
                return string.Empty;
            case ListStyleType.Disc:
                return "•";
            case ListStyleType.Circle:
                return "◦";
            case ListStyleType.Square:
                return "▪";
            case ListStyleType.DisclosureOpen:
                return "▾";
            case ListStyleType.DisclosureClosed:
                return "▸";
            case ListStyleType.LowerAlpha or ListStyleType.UpperAlpha when value >= 1:
                var letters = new StringBuilder();
                for (long rest = value; rest > 0; rest = (rest - 1) / 26)
                {
                    letters.Insert(0, (char)((type == ListStyleType.LowerAlpha ? 'a' : 'A') + (int)((rest - 1) % 26)));
                }

                return letters.ToString();
            case ListStyleType.LowerRoman or ListStyleType.UpperRoman when value is >= 1 and <= 3999:
                ReadOnlySpan<int> values = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
                string[] symbols = ["M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I"];
                var roman = new StringBuilder();
                var remaining = value;
                for (var i = 0; i < values.Length; i++)
                {
                    for (; remaining >= values[i]; remaining -= values[i])
                    {
                        roman.Append(symbols[i]);
                    }
                }

                return type == ListStyleType.LowerRoman ? roman.ToString().ToLowerInvariant() : roman.ToString();
            default:
                return value.ToString(CultureInfo.InvariantCulture);
        }
    }

    // The marker of a list item: the ::marker content if it has one, else list-style-image if it loaded, else the
    // list-style-type text of the list-item counter. Outside markers are a ListMarkerBox, inside markers inline content.
    private void AddListMarker(Element element, ComputedStyle style, List<Box> children)
    {
        if (style.ListStyleType is ListStyleType.DisclosureOpen or ListStyleType.DisclosureClosed)
        {
            // The summary of a details element (#1235): its triangle, not a counter.
            children.Add(DisclosureTriangle(style));
            return;
        }

        var pseudo = ElementStyle.Of(element)?.Marker;
        var markerStyle = ComputedStyle.CreateAnonymous(pseudo ?? style, new Display(DisplayOutside.Inline, DisplayInside.Flow, false));
        var inside = style.ListStylePosition == ListStylePosition.Inside;
        string? text;
        if (pseudo is not null)
        {
            EnterCounters(null, pseudo, element);
        }

        if (pseudo?.Content is { } items)
        {
            text = ResolveContent(element, pseudo, items);
        }
        else if (AddImageMarker(style, markerStyle, inside, children))
        {
            return;
        }
        else if (style.ListStyleType == ListStyleType.None)
        {
            text = null;
        }
        else
        {
            var bullet = style.ListStyleType is ListStyleType.Disc or ListStyleType.Circle or ListStyleType.Square;
            text = FormatCounter(Find(ListItemCounter, element).Value, style.ListStyleType) + (bullet ? " " : ". ");
        }

        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        children.Add(inside ? new TextBox(null, markerStyle, text) : new ListMarkerBox(null, markerStyle, text));
    }

    // list-style-image: a url() image that decoded, or a gradient (1em square, CSS Lists 3, §3.1); false falls back to the type.
    private bool AddImageMarker(ComputedStyle style, ComputedStyle markerStyle, bool inside, List<Box> children)
    {
        Primitives.Size size;
        BackgroundImage? resolved = null;
        switch (style.ListStyleImage)
        {
            case UrlImage { Url: var url } when _images.TryGetImage(url, out var natural, out var image):
                size = natural is { Width: > 0, Height: > 0 } ? natural : new Primitives.Size(markerStyle.FontSize, markerStyle.FontSize);
                resolved = new BackgroundImage(image, natural, natural is { Width: > 0, Height: > 0 } ? null : _images.GetNaturalRatio(image));
                if (inside)
                {
                    children.Add(new ReplacedBox(null, markerStyle, image, size));
                    children.Add(new TextBox(null, markerStyle, " "));
                    return true;
                }

                break;
            case Gradient:
                size = new Primitives.Size(markerStyle.FontSize, markerStyle.FontSize);
                break;
            default:
                return false;
        }

        // The image is painted as the marker box's only background layer, at its size.
        var layer = BackgroundLayer.Initial with
        {
            Image = style.ListStyleImage,
            Repeat = BackgroundRepeat.NoRepeat,
            Size = new BackgroundSize(BackgroundSizeKind.Explicit, new LengthPercentageAuto(size.Width, LengthKind.Length),
                new LengthPercentageAuto(size.Height, LengthKind.Length)),
        };
        var imageStyle = markerStyle with { BackgroundLayers = [layer] };
        if (inside)
        {
            children.Add(new ReplacedBox(null, imageStyle, null, size));
            children.Add(new TextBox(null, markerStyle, " "));
            return true;
        }

        children.Add(new ListMarkerBox(null, imageStyle, string.Empty, resolved is null ? null : [resolved]) { ImageSize = size });
        return true;
    }
}
