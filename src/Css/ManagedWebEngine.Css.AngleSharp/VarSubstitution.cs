using System.Text;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// The style engine side of custom properties and var() (#1144, CSS Variables 1): the custom properties of an element
/// (cascaded, inherited, var() inside them substituted, cycles invalid) and the substitution of var() into the cascaded
/// values that are still <see cref="CssUnresolved"/>, parsed again through the parser as the value of their property.
/// A value that cannot be substituted or does not parse is invalid at computed-value time: it becomes unset (inherited for
/// inherited properties, initial for the others). Elements without custom properties or var() pay nothing but a check.
/// </summary>
internal static class VarSubstitution
{
    private static readonly CssWideKeyword Unset = new(WideKeyword.Unset);

    /// <summary>The computed custom properties: the inherited ones, overridden by the cascaded declarations.</summary>
    public static IReadOnlyDictionary<string, string> CustomProperties(
        List<MatchedRule> matched, PseudoElement pseudo, DeclarationBlock? styleAttribute, IReadOnlyDictionary<string, string> inherited)
    {
        // The same order as the cascade of the longhands: origin and importance, style attribute, cascade layers (reversed
        // for !important), specificity, order.
        List<(int Rank, bool StyleAttribute, int Layer, Specificity Specificity, int Order, int Index, CustomPropertyDeclaration Declaration)>? entries = null;
        foreach (var rule in matched)
        {
            var declarations = rule.Declarations.CustomProperties;
            if (declarations.Count == 0 || rule.Selector.PseudoElement != pseudo)
            {
                continue;
            }

            for (var i = 0; i < declarations.Count; i++)
            {
                var important = declarations[i].Important;
                var layer = important ? -rule.Layer.Rank : rule.Layer.Rank;
                (entries ??= []).Add((AngleSharpStyleEngine.Rank(rule.Origin, important), false, layer, rule.Selector.Specificity, rule.Order, i, declarations[i]));
            }
        }

        if (styleAttribute is not null)
        {
            var declarations = styleAttribute.CustomProperties;
            for (var i = 0; i < declarations.Count; i++)
            {
                (entries ??= []).Add((AngleSharpStyleEngine.Rank(CssOrigin.Author, declarations[i].Important), true, 0, default, int.MaxValue, i, declarations[i]));
            }
        }

        if (entries is null)
        {
            return inherited;
        }

        entries.Sort((a, b) =>
        {
            var result = a.Rank.CompareTo(b.Rank);
            if (result == 0)
            {
                result = a.StyleAttribute.CompareTo(b.StyleAttribute);
            }

            if (result == 0)
            {
                result = a.Layer.CompareTo(b.Layer);
            }

            if (result == 0)
            {
                result = a.Specificity.CompareTo(b.Specificity);
            }

            if (result == 0)
            {
                result = a.Order.CompareTo(b.Order);
            }

            return result == 0 ? a.Index.CompareTo(b.Index) : result;
        });

        var declared = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            declared[entry.Declaration.Name] = entry.Declaration.Value;
        }

        var computed = new Dictionary<string, string>(inherited, StringComparer.Ordinal);
        var pending = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in declared)
        {
            switch (value.ToLowerInvariant())
            {
                case "initial":
                    // The initial value of a custom property is the guaranteed-invalid value: as if it were not set.
                    computed.Remove(name);
                    break;
                case "inherit" or "unset":
                    // Custom properties inherit: the inherited value stays.
                    break;
                default:
                    if (UnresolvedDeclarations.Contains(value))
                    {
                        computed.Remove(name);
                        pending[name] = value;
                    }
                    else
                    {
                        computed[name] = value;
                    }

                    break;
            }
        }

        if (pending.Count > 0)
        {
            new Resolver(computed, pending).ResolveAll();
        }

        return computed;
    }

    /// <summary>Substitutes the custom properties into every unresolved cascaded value, in place.</summary>
    public static void Substitute(Dictionary<PropertyId, CssValue> values, IReadOnlyDictionary<string, string> customProperties, ICssParser parser, DocumentMode mode)
    {
        List<PropertyId>? unresolved = null;
        foreach (var (property, value) in values)
        {
            if (value is CssUnresolved)
            {
                (unresolved ??= []).Add(property);
            }
        }

        if (unresolved is null)
        {
            return;
        }

        // The longhands of one shorthand share its text: parse it once.
        var parsed = new Dictionary<(string Property, string Text), DeclarationBlock?>();
        foreach (var property in unresolved)
        {
            var value = (CssUnresolved)values[property];
            var text = Substitute(value.Text, name => customProperties.GetValueOrDefault(name));
            DeclarationBlock? block = null;
            if (text is not null && !parsed.TryGetValue((value.Property, text), out block))
            {
                block = text.Trim().Length == 0
                    ? null
                    : parser.ParseDeclarations(value.Property + ": " + text, new CssParseOptions(value.BaseUrl, CssOrigin.Author) { Mode = mode });
                parsed[(value.Property, text)] = block;
            }

            var result = block?.Declarations.LastOrDefault(d => d.Property == property).Value;
            values[property] = result is null or CssUnresolved ? Unset : result;
        }
    }

    /// <summary>
    /// The text with every var() replaced by the value of its custom property, or by its fallback (itself substituted)
    /// if the property is not set; null if a var() has neither, or is malformed.
    /// </summary>
    public static string? Substitute(string text, Func<string, string?> lookup)
    {
        var index = IndexOfVar(text, 0);
        if (index < 0)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        var position = 0;
        while (index >= 0)
        {
            builder.Append(text, position, index - position);
            var open = index + "var(".Length;
            var close = Scan(text, open, stopAtComma: false);
            if (close < 0)
            {
                return null;
            }

            var comma = Scan(text, open, stopAtComma: true);
            var hasFallback = comma < close;
            var name = text[open..(hasFallback ? comma : close)].Trim();
            if (!name.StartsWith("--", StringComparison.Ordinal))
            {
                return null;
            }

            var value = lookup(name);
            if (value is null)
            {
                if (!hasFallback || Substitute(text[(comma + 1)..close].Trim(), lookup) is not { } fallback)
                {
                    return null;
                }

                value = fallback;
            }

            builder.Append(value);
            position = close + 1;
            index = IndexOfVar(text, position);
        }

        builder.Append(text, position, text.Length - position);
        return builder.ToString();
    }

    // The next var( outside strings that is not the end of a longer name (e.g. not "somevar(").
    private static int IndexOfVar(string text, int start)
    {
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                i = EndOfString(text, i);
                continue;
            }

            if (c is 'v' or 'V' && string.Compare(text, i, "var(", 0, 4, StringComparison.OrdinalIgnoreCase) == 0
                && (i == 0 || !(char.IsAsciiLetterOrDigit(text[i - 1]) || text[i - 1] is '-' or '_')))
            {
                return i;
            }
        }

        return -1;
    }

    // From just inside an opening parenthesis: the index of its closing parenthesis, or with stopAtComma of the first
    // comma at its own nesting level if that comes first; -1 if it is not closed.
    private static int Scan(string text, int start, bool stopAtComma)
    {
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '"' or '\'':
                    i = EndOfString(text, i);
                    break;
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}':
                    if (depth == 0)
                    {
                        return i;
                    }

                    depth--;
                    break;
                case ',' when stopAtComma && depth == 0:
                    return i;
            }
        }

        return -1;
    }

    private static int EndOfString(string text, int start)
    {
        var quote = text[start];
        for (var i = start + 1; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == quote)
            {
                return i;
            }
        }

        return text.Length;
    }

    // Resolves custom properties that contain var() in dependency order; the properties of a cycle are invalid
    // (CSS Variables 1, 2.3), and so is one whose var() can be neither substituted nor fall back.
    private sealed class Resolver(Dictionary<string, string> computed, Dictionary<string, string> pending)
    {
        private readonly HashSet<string> _done = new(StringComparer.Ordinal);
        private readonly List<string> _stack = [];
        private readonly HashSet<string> _cyclic = new(StringComparer.Ordinal);

        public void ResolveAll()
        {
            foreach (var name in pending.Keys)
            {
                Resolve(name);
            }
        }

        private string? Resolve(string name)
        {
            if (!pending.TryGetValue(name, out var text) || _done.Contains(name))
            {
                return computed.GetValueOrDefault(name);
            }

            var onStack = _stack.IndexOf(name);
            if (onStack >= 0)
            {
                for (var i = onStack; i < _stack.Count; i++)
                {
                    _cyclic.Add(_stack[i]);
                }

                return null;
            }

            _stack.Add(name);
            var value = Substitute(text, Resolve);
            _stack.RemoveAt(_stack.Count - 1);
            _done.Add(name);
            if (value is null || _cyclic.Contains(name))
            {
                computed.Remove(name);
                return null;
            }

            computed[name] = value;
            return value;
        }
    }
}
