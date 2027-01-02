using System.Text;

namespace ManagedWebEngine.Dom;

/// <summary>
/// A CSS style sheet as CSSOM shows it (#1452): the sheet of a <c>&lt;style&gt;</c> or <c>&lt;link rel=stylesheet&gt;</c>
/// element, or a constructed one (<c>new CSSStyleSheet()</c>). It keeps a mutable rule model of the sheet's text
/// (<see cref="CssRuleModel"/>); every change through CSSOM bumps <see cref="Version"/> and marks the sheet's scope dirty,
/// and Core parses <see cref="Text"/>, the serialization of the rules, again for the style engine (contracts.md 9.118).
/// </summary>
public sealed class CssStyleSheet
{
    private readonly List<CssRuleModel> _rules = [];
    private bool _disabled;
    private string _constructedMedia = string.Empty;

    /// <summary>A constructed sheet (<c>new CSSStyleSheet()</c>), empty.</summary>
    public CssStyleSheet()
    {
        IsConstructed = true;
    }

    /// <summary>
    /// The sheet of a style or link element, with the rules of <paramref name="text"/>; <paramref name="baseHref"/> is the URL
    /// its relative URLs resolve against (a linked sheet's response URL), <paramref name="href"/> the URL scripts see.
    /// </summary>
    public CssStyleSheet(Element ownerNode, string text, string? href, bool originClean, string? baseHref = null)
    {
        ArgumentNullException.ThrowIfNull(ownerNode);
        ArgumentNullException.ThrowIfNull(text);
        OwnerNode = ownerNode;
        SourceText = text;
        Href = href;
        BaseHref = baseHref ?? href;
        OriginClean = originClean;
        _rules.AddRange(CssRuleModel.ParseList(text, this, null, allowImports: true));
        InitialRules = [.. _rules];
    }

    /// <summary>
    /// The rules of an element's sheet as parsed from its text, before any CSSOM change (#1616): Core matches them with the
    /// element's own parsed sheet, so the first insertRule or deleteRule keeps the other parsed rules. Empty for a
    /// constructed sheet.
    /// </summary>
    public IReadOnlyList<CssRuleModel> InitialRules { get; } = [];

    /// <summary>The style or link element of the sheet; null for a constructed sheet.</summary>
    public Element? OwnerNode { get; }

    /// <summary>The element's text the sheet was made from (a style element's sheet is made again when its text changes).</summary>
    public string? SourceText { get; }

    /// <summary>
    /// The sheet's URL as scripts see it: a linked sheet's request URL, before any redirect (a redirect's target of a
    /// cross-origin response stays hidden, as in Chrome); null for a style element's and a constructed sheet.
    /// </summary>
    public string? Href { get; }

    /// <summary>The URL the sheet's relative URLs resolve against: a linked sheet's response URL, after redirects.</summary>
    public string? BaseHref { get; }

    /// <summary>CSSOM's origin-clean flag: false for a cross-origin sheet loaded without CORS, whose rules scripts may not read.</summary>
    public bool OriginClean { get; } = true;

    public bool IsConstructed { get; }

    /// <summary>The media of a constructed sheet (its options' media); an element's sheet reads its media attribute.</summary>
    public string ConstructedMedia
    {
        get => _constructedMedia;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_constructedMedia != value)
            {
                _constructedMedia = value;
                Changed();
            }
        }
    }

    /// <summary>The disabled flag: a disabled sheet does not apply.</summary>
    public bool Disabled
    {
        get => _disabled;
        set
        {
            if (_disabled != value)
            {
                _disabled = value;
                Changed();
            }
        }
    }

    /// <summary>The top-level rules, live.</summary>
    public IReadOnlyList<CssRuleModel> Rules => _rules;

    /// <summary>The rules' serialization, what the style engine parses; setting it replaces every rule (<c>replaceSync</c>).</summary>
    public string Text
    {
        get => CssRuleModel.Serialize(_rules, string.Empty);
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _rules.Clear();
            _rules.AddRange(CssRuleModel.ParseList(value, this, null, allowImports: !IsConstructed));
            Changed();
        }
    }

    /// <summary>Counts the changes of the rules and of the disabled flag; 0 while the sheet is as its source.</summary>
    public int Version { get; private set; }

    /// <summary>The engine's parsed sheet for <see cref="Version"/>; opaque to the DOM.</summary>
    public object? EngineData { get; set; }

    /// <summary>The script binding's wrapper of this sheet, as <see cref="EventTarget.ScriptWrapper"/>.</summary>
    public object? ScriptWrapper { get; set; }

    /// <summary>The documents and shadow roots that adopt this sheet.</summary>
    internal List<Node> Adopters { get; } = [];

    /// <summary>CSSOM <c>insertRule</c>: inserts one rule at <paramref name="index"/> and returns the index.</summary>
    public int InsertRule(string rule, int index) => CssRuleModel.Insert(_rules, rule, index, this, null, allowImports: !IsConstructed);

    /// <summary>CSSOM <c>deleteRule</c>.</summary>
    public void DeleteRule(int index) => CssRuleModel.Delete(_rules, index, this);

    /// <summary>Bumps the version and marks the scope of the sheet dirty: its owner's tree, or every document and shadow root adopting it.</summary>
    public void Changed()
    {
        Version++;
        foreach (var adopter in Adopters)
        {
            if (adopter is ShadowRoot root)
            {
                root.MarkStyleSheetsDirty();
            }
            else
            {
                ((Document)adopter).MarkDocumentStyleSheetsDirty();
            }
        }

        if (OwnerNode is { } owner)
        {
            if (owner.GetRoot() is ShadowRoot root)
            {
                root.MarkStyleSheetsDirty();
            }
            else if (owner.InDocumentTree)
            {
                owner.NodeDocument.MarkDocumentStyleSheetsDirty();
            }
        }
    }

    /// <summary>
    /// The sheet of a style element now: the one it has while its text is unchanged, else a new one from its text. Null for
    /// an element that is not a style element or is not connected.
    /// </summary>
    public static CssStyleSheet? OfStyleElement(Element style)
    {
        ArgumentNullException.ThrowIfNull(style);
        if (!style.IsHtml || style.LocalName != HtmlNames.Style || !style.IsConnected)
        {
            return null;
        }

        var text = style.TextContent ?? string.Empty;
        if (style.CssSheet is not { } sheet || !string.Equals(sheet.SourceText, text, StringComparison.Ordinal))
        {
            sheet = new CssStyleSheet(style, text, null, originClean: true);
            style.CssSheet = sheet;
        }

        return sheet;
    }
}

/// <summary>The kind of a CSS rule; the values of the style, import, media, font-face, page, keyframes and supports kinds are CSSRule.type's.</summary>
public enum CssRuleKind : byte
{
    Other = 0,
    Style = 1,
    Import = 3,
    Media = 4,
    FontFace = 5,
    Page = 6,
    Keyframes = 7,
    Keyframe = 8,
    Namespace = 10,
    Supports = 12,
    LayerBlock = 100,
    LayerStatement = 101,
    Container = 102,
}

/// <summary>
/// One rule of a <see cref="CssStyleSheet"/>: its prelude as written (whitespace collapsed: the selector of a style rule,
/// <c>@media screen</c> of a media rule), the text of its declarations for the rules with a declaration block, and its child
/// rules for the grouping rules (media, supports, layer block, container) and keyframes.
/// </summary>
public sealed class CssRuleModel
{
    private string _body = string.Empty;
    private string _prelude = string.Empty;

    // An unknown at-rule with a block (@foo { ... }) rather than a statement (@foo ...;).
    private bool _unknownWithBlock;

    // The at-rules Chrome's insertRule accepts besides those with an own kind; another at-keyword is a SyntaxError there.
    private static readonly HashSet<string> KnownOtherAtRules = new(StringComparer.Ordinal)
    {
        "property", "counter-style", "font-feature-values", "font-palette-values", "scope", "starting-style",
        "view-transition", "position-try",
    };

    private CssRuleModel(CssRuleKind kind, CssStyleSheet sheet, CssRuleModel? parent)
    {
        Kind = kind;
        ParentStyleSheet = sheet;
        ParentRule = parent;
    }

    public CssRuleKind Kind { get; }

    public CssStyleSheet ParentStyleSheet { get; }

    public CssRuleModel? ParentRule { get; }

    /// <summary>The at-keyword lower case (<c>media</c>, <c>-webkit-keyframes</c>); empty for a style rule and a keyframe.</summary>
    public string AtName { get; private set; } = string.Empty;

    /// <summary>
    /// The prelude: a style rule's selector, a keyframe's key text (from and to written as 0% and 100%), an at-rule's text
    /// after its keyword.
    /// </summary>
    public string Prelude
    {
        get => _prelude;
        set
        {
            _prelude = Kind == CssRuleKind.Keyframe ? KeyText(value) : Collapse(value);
            ParentStyleSheet.Changed();
        }
    }

    /// <summary>The declarations' text of a style, font-face, page or keyframe rule.</summary>
    public string Body
    {
        get => _body;
        set
        {
            _body = value.Trim();
            ParentStyleSheet.Changed();
        }
    }

    /// <summary>The child rules of a grouping or keyframes rule; null for the others.</summary>
    public List<CssRuleModel>? Children { get; private set; }

    /// <summary>The script binding's wrapper of this rule.</summary>
    public object? ScriptWrapper { get; set; }

    /// <summary>The rule's own serialization (CSSOM <c>cssText</c>, whitespace as Chrome writes it).</summary>
    public string CssText => ToCssText(null);

    /// <summary>
    /// The rule's serialization with the declarations of its style and keyframe rules (its own and its children's) as
    /// <paramref name="declarations"/> writes them (the script binding normalizes them as the cascade parses them); null
    /// keeps them as written. Nested rules of a style rule follow its declarations.
    /// </summary>
    public string ToCssText(Func<string, string>? declarations) => Serialize(this, string.Empty, declarations);

    /// <summary>The declarations of a style rule's body, without the nested rules (CSS Nesting) in it.</summary>
    public string Declarations => SplitBody(_body).Declarations;

    /// <summary>The nested rules of a style rule's body as written; empty when it has none.</summary>
    public string NestedRules => SplitBody(_body).Nested;

    /// <summary>Replaces the declarations of the body and keeps its nested rules (<c>CSSStyleRule.style</c>).</summary>
    public void SetDeclarations(string declarations)
    {
        var nested = NestedRules;
        Body = nested.Length == 0 ? declarations : declarations.Trim() + " " + nested;
    }

    /// <summary>Inserts one rule into a grouping rule (<c>CSSGroupingRule.insertRule</c>).</summary>
    public int InsertRule(string rule, int index) =>
        Insert(Children ?? throw NoChildren("insertRule"), rule, index, ParentStyleSheet, this, allowImports: false);

    public void DeleteRule(int index) => Delete(Children ?? throw NoChildren("deleteRule"), index, ParentStyleSheet);

    private static DomException NoChildren(string method) =>
        new("HierarchyRequestError", $"Failed to execute '{method}' on 'CSSGroupingRule': This rule cannot hold child rules.");

    /// <summary>A keyframe selector as CSSOM shows it: from and to as 0% and 100%, the keys joined by ", ".</summary>
    public static string KeyText(string selector) =>
        string.Join(", ", Collapse(selector).Split(',', StringSplitOptions.TrimEntries).Select(key => key.ToLowerInvariant() switch
        {
            "from" => "0%",
            "to" => "100%",
            _ => key,
        }));

    /// <summary>
    /// Parses exactly one rule for <paramref name="sheet"/> (no change to it), or null when the text is not one valid rule.
    /// </summary>
    public static CssRuleModel? ParseOne(string text, CssStyleSheet sheet, CssRuleModel? parent)
    {
        var rules = ParseList(text, sheet, parent, allowImports: true, strict: true);
        return rules is [{ } rule] ? rule : null;
    }

    internal static int Insert(List<CssRuleModel> list, string text, int index, CssStyleSheet sheet, CssRuleModel? parent, bool allowImports)
    {
        if (index < 0 || index > list.Count)
        {
            throw new DomException("IndexSizeError",
                $"Failed to execute 'insertRule' on '{(parent is null ? "CSSStyleSheet" : "CSSGroupingRule")}': The index provided ({index}) is larger than the maximum index ({list.Count}).");
        }

        var rule = ParseOne(text, sheet, parent?.Kind == CssRuleKind.Keyframes ? null : parent)
            ?? throw new DomException("SyntaxError", $"Failed to execute 'insertRule' on 'CSSStyleSheet': Failed to parse the rule '{text}'.");
        if (rule.Kind == CssRuleKind.Import && !allowImports)
        {
            throw sheet.IsConstructed && parent is null
                ? new DomException("SyntaxError", "Failed to execute 'insertRule' on 'CSSStyleSheet': Can't insert @import rules into a constructed stylesheet.")
                : new DomException("HierarchyRequestError", "Failed to execute 'insertRule' on 'CSSGroupingRule': '@import' rules cannot be inserted inside a group rule.");
        }

        // CSSOM "insert a CSS rule": @import only before every other rule (but after other @import and @layer statements),
        // and no other rule before an @import.
        if (rule.Kind == CssRuleKind.Import && list.Take(index).Any(r => r.Kind is not (CssRuleKind.Import or CssRuleKind.LayerStatement)))
        {
            throw new DomException("HierarchyRequestError", "Failed to execute 'insertRule' on 'CSSStyleSheet': Failed to insert the rule.");
        }

        if (rule.Kind is not (CssRuleKind.Import or CssRuleKind.LayerStatement) && list.Skip(index).Any(r => r.Kind == CssRuleKind.Import))
        {
            throw new DomException("HierarchyRequestError", "Failed to execute 'insertRule' on 'CSSStyleSheet': Failed to insert the rule.");
        }

        list.Insert(index, rule);
        sheet.Changed();
        return index;
    }

    internal static void Delete(List<CssRuleModel> list, int index, CssStyleSheet sheet)
    {
        if (index < 0 || index >= list.Count)
        {
            throw new DomException("IndexSizeError",
                $"Failed to execute 'deleteRule' on 'CSSStyleSheet': The index provided ({index}) is larger than the maximum index ({list.Count - 1}).");
        }

        list.RemoveAt(index);
        sheet.Changed();
    }

    /// <summary>Appends a keyframe rule to a keyframes rule (<c>appendRule</c>); false when the text is no keyframe.</summary>
    public bool AppendKeyframe(string text)
    {
        if (Kind != CssRuleKind.Keyframes || Children is null)
        {
            return false;
        }

        var keyframes = ParseList(text, ParentStyleSheet, this, allowImports: false, strict: true, keyframes: true);
        if (keyframes is not [{ } keyframe])
        {
            return false;
        }

        Children.Add(keyframe);
        ParentStyleSheet.Changed();
        return true;
    }

    // ---- Parsing: the text is split into rules at the top level (CSS Syntax 3's consume a list of rules, without validation
    // of the parts: the style engine parses the result again).

    internal static List<CssRuleModel> ParseList(string text, CssStyleSheet sheet, CssRuleModel? parent, bool allowImports,
        bool strict = false, bool keyframes = false)
    {
        var rules = new List<CssRuleModel>();
        var position = 0;
        var seenOther = false;
        while (true)
        {
            SkipWhitespaceAndComments(text, ref position, topLevel: parent is null && !strict);
            if (position >= text.Length)
            {
                break;
            }

            var start = position;
            var end = ScanPrelude(text, ref position);
            var prelude = text[start..end].Trim();
            string? body = null;
            if (position < text.Length && text[position] == '{')
            {
                position++;
                var bodyStart = position;
                var bodyEnd = ScanBlock(text, ref position);
                body = text[bodyStart..bodyEnd];
            }
            else if (position < text.Length)
            {
                position++; // the ';'
            }

            var rule = keyframes ? Keyframe(prelude, body, sheet, parent) : Make(prelude, body, sheet, parent);
            if (strict && rule is { Kind: CssRuleKind.Other } && !KnownOtherAtRules.Contains(rule.AtName))
            {
                return [];
            }

            if (rule is null)
            {
                if (strict)
                {
                    return [];
                }

                continue;
            }

            if (rule.Kind == CssRuleKind.Import && (!allowImports || seenOther))
            {
                if (strict)
                {
                    rules.Add(rule);
                }

                continue;
            }

            if (rule.Kind is not (CssRuleKind.Import or CssRuleKind.LayerStatement))
            {
                seenOther = true;
            }

            rules.Add(rule);
        }

        return rules;
    }

    private static CssRuleModel? Keyframe(string prelude, string? body, CssStyleSheet sheet, CssRuleModel? parent) =>
        body is null || prelude.Length == 0 || prelude.StartsWith('@')
            ? null
            : new CssRuleModel(CssRuleKind.Keyframe, sheet, parent) { _prelude = KeyText(prelude), _body = body.Trim() };

    private static CssRuleModel? Make(string prelude, string? body, CssStyleSheet sheet, CssRuleModel? parent)
    {
        if (prelude.Length == 0)
        {
            return null;
        }

        if (prelude[0] != '@')
        {
            return body is null ? null : new CssRuleModel(CssRuleKind.Style, sheet, parent) { _prelude = Collapse(prelude), _body = body.Trim() };
        }

        var nameEnd = 1;
        while (nameEnd < prelude.Length && (char.IsAsciiLetterOrDigit(prelude[nameEnd]) || prelude[nameEnd] is '-' or '_'))
        {
            nameEnd++;
        }

        var name = prelude[1..nameEnd].ToLowerInvariant();
        var rest = Collapse(prelude[nameEnd..]);
        var kind = name switch
        {
            "media" when body is not null => CssRuleKind.Media,
            "supports" when body is not null => CssRuleKind.Supports,
            "container" when body is not null => CssRuleKind.Container,
            "layer" when body is not null => CssRuleKind.LayerBlock,
            "layer" when rest.Length > 0 => CssRuleKind.LayerStatement,
            "font-face" when body is not null => CssRuleKind.FontFace,
            "page" when body is not null => CssRuleKind.Page,
            "keyframes" or "-webkit-keyframes" when body is not null && rest.Length > 0 => CssRuleKind.Keyframes,
            "import" when body is null && rest.Length > 0 => CssRuleKind.Import,
            "namespace" when body is null && rest.Length > 0 => CssRuleKind.Namespace,
            "charset" => (CssRuleKind?)null,
            _ when name.Length > 0 => CssRuleKind.Other,
            _ => null,
        };
        if (kind is not { } known)
        {
            return null;
        }

        var rule = new CssRuleModel(known, sheet, parent) { AtName = name, _prelude = rest };
        switch (known)
        {
            case CssRuleKind.Media or CssRuleKind.Supports or CssRuleKind.Container or CssRuleKind.LayerBlock:
                rule.Children = ParseList(body!, sheet, rule, allowImports: false);
                break;
            case CssRuleKind.Keyframes:
                rule.Children = ParseList(body!, sheet, rule, allowImports: false, keyframes: true);
                break;
            case CssRuleKind.FontFace or CssRuleKind.Page:
                rule._body = body!.Trim();
                break;
            case CssRuleKind.Other:
                rule._body = body?.Trim() ?? string.Empty;
                rule._unknownWithBlock = body is not null;
                break;
        }

        return rule;
    }

    // A style rule's body split into its declarations and its nested rules (blocks), each as written.
    private static (string Declarations, string Nested) SplitBody(string body)
    {
        if (!body.Contains('{', StringComparison.Ordinal))
        {
            return (body, string.Empty);
        }

        var declarations = new StringBuilder();
        var nested = new StringBuilder();
        var position = 0;
        while (true)
        {
            SkipWhitespaceAndComments(body, ref position, topLevel: false);
            if (position >= body.Length)
            {
                break;
            }

            var start = position;
            var end = ScanPrelude(body, ref position);
            if (position < body.Length && body[position] == '{')
            {
                position++;
                ScanBlock(body, ref position);
                nested.Append(nested.Length > 0 ? " " : string.Empty).Append(body, start, position - start);
                continue;
            }

            declarations.Append(declarations.Length > 0 ? " " : string.Empty).Append(body.AsSpan(start, end - start).Trim()).Append(';');
            position = Math.Min(body.Length, position + 1);
        }

        return (declarations.ToString(), nested.ToString());
    }

    // The end of a prelude: before the '{' or ';' at nesting depth 0 (or the text's end); strings and comments skipped.
    private static int ScanPrelude(string text, ref int position)
    {
        var depth = 0;
        while (position < text.Length)
        {
            var c = text[position];
            if (c is '"' or '\'')
            {
                SkipString(text, ref position);
                continue;
            }

            if (c == '/' && position + 1 < text.Length && text[position + 1] == '*')
            {
                SkipComment(text, ref position);
                continue;
            }

            if (c is '(' or '[')
            {
                depth++;
            }
            else if (c is ')' or ']')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0 && c is '{' or ';')
            {
                return position;
            }

            position++;
        }

        return position;
    }

    // From after a '{' to its matching '}' (or the text's end, which closes every open block); returns the body's end.
    private static int ScanBlock(string text, ref int position)
    {
        var depth = 1;
        while (position < text.Length)
        {
            var c = text[position];
            if (c is '"' or '\'')
            {
                SkipString(text, ref position);
                continue;
            }

            if (c == '/' && position + 1 < text.Length && text[position + 1] == '*')
            {
                SkipComment(text, ref position);
                continue;
            }

            if (c == '{')
            {
                depth++;
            }
            else if (c == '}' && --depth == 0)
            {
                position++;
                return position - 1;
            }

            position++;
        }

        return position;
    }

    private static void SkipString(string text, ref int position)
    {
        var quote = text[position++];
        while (position < text.Length && text[position] != quote && text[position] != '\n')
        {
            position += text[position] == '\\' ? 2 : 1;
        }

        position = Math.Min(text.Length, position + 1);
    }

    private static void SkipComment(string text, ref int position)
    {
        var end = text.IndexOf("*/", position + 2, StringComparison.Ordinal);
        position = end < 0 ? text.Length : end + 2;
    }

    private static void SkipWhitespaceAndComments(string text, ref int position, bool topLevel)
    {
        while (position < text.Length)
        {
            if (char.IsWhiteSpace(text[position]))
            {
                position++;
            }
            else if (text[position] == '/' && position + 1 < text.Length && text[position + 1] == '*')
            {
                SkipComment(text, ref position);
            }
            else if (topLevel && string.CompareOrdinal(text, position, "<!--", 0, 4) == 0)
            {
                position += 4;
            }
            else if (topLevel && string.CompareOrdinal(text, position, "-->", 0, 3) == 0)
            {
                position += 3;
            }
            else
            {
                return;
            }
        }
    }

    // Whitespace runs outside strings become one space; comments go.
    private static string Collapse(string text)
    {
        var builder = new StringBuilder(text.Length);
        var position = 0;
        while (position < text.Length)
        {
            var c = text[position];
            if (c is '"' or '\'')
            {
                var start = position;
                SkipString(text, ref position);
                builder.Append(text, start, position - start);
                continue;
            }

            if (c == '/' && position + 1 < text.Length && text[position + 1] == '*')
            {
                SkipComment(text, ref position);
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (builder.Length > 0 && builder[^1] != ' ')
                {
                    builder.Append(' ');
                }

                position++;
                continue;
            }

            builder.Append(c);
            position++;
        }

        return builder.ToString().Trim();
    }

    // ---- Serialization, as Chrome writes cssText: "sel { a: b; }", grouping rules with their children on own lines.

    internal static string Serialize(IReadOnlyList<CssRuleModel> rules, string indent, Func<string, string>? declarations = null) =>
        string.Join("\n", rules.Select(rule => indent + Serialize(rule, indent, declarations)));

    private static string Serialize(CssRuleModel rule, string indent, Func<string, string>? declarations)
    {
        string Block(string head, string body) => body.Length == 0 ? head + " { }" : head + " { " + body + " }";
        string Group(string head)
        {
            var inner = Serialize(rule.Children!, indent + "  ", declarations);
            return rule.Children!.Count == 0 ? head + " {\n" + indent + "}" : head + " {\n" + inner + "\n" + indent + "}";
        }

        string Body()
        {
            if (declarations is null)
            {
                return rule._body;
            }

            var (own, nested) = SplitBody(rule._body);
            var text = declarations(own);
            return nested.Length == 0 ? text : (text + " " + nested).Trim();
        }

        return rule.Kind switch
        {
            CssRuleKind.Style or CssRuleKind.Keyframe => Block(rule._prelude, Body()),
            CssRuleKind.FontFace or CssRuleKind.Page => Block(("@" + rule.AtName + " " + rule._prelude).TrimEnd(), rule._body),
            CssRuleKind.Media or CssRuleKind.Supports or CssRuleKind.Container or CssRuleKind.LayerBlock or CssRuleKind.Keyframes =>
                Group(("@" + rule.AtName + " " + rule._prelude).TrimEnd()),
            CssRuleKind.Other when rule._unknownWithBlock => Block(("@" + rule.AtName + " " + rule._prelude).TrimEnd(), rule._body),
            _ => ("@" + rule.AtName + " " + rule._prelude).TrimEnd() + ";",
        };
    }
}
