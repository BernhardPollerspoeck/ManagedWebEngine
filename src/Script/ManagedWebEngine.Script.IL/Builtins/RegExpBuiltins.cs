using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ManagedWebEngine.Script.Parser;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>A RegExp instance: [[OriginalSource]], [[OriginalFlags]] and the translated .NET program ([[RegExpMatcher]]).</summary>
internal sealed class JsRegExp : JsObject
{
    public JsRegExp(JsObject? prototype) : base(prototype)
    {
        Internal = "RegExp";
        DefineOwn("lastIndex", new PropertySlot(0.0, PropertyFlags.Writable));
    }

    public string Source = string.Empty;
    public string Flags = string.Empty;

    /// <summary>[[LegacyFeaturesEnabled]] (RegExp legacy features proposal): made by %RegExp% itself, not by a subclass.</summary>
    public bool LegacyFeaturesEnabled = true;
    public RegExpProgram Program = null!;
}

/// <summary>A .NET Regex whose match timeout the realm sets before every match: the rest of the script's time limit.</summary>
internal sealed class TimedRegex(string pattern, RegexOptions options) : Regex(pattern, options)
{
    public void SetTimeout(TimeSpan timeout) => internalMatchTimeout = timeout;
}

/// <summary>A translated pattern with its Regex, cached per realm by pattern and flags.</summary>
internal sealed class RegExpProgram
{
    /// <summary>The executions after which the Regex is rebuilt with <see cref="RegexOptions.Compiled"/>.</summary>
    public const int HotThreshold = 64;

    /// <summary>The pattern length from which the Regex is built with <see cref="RegexOptions.Compiled"/> right away.</summary>
    public const int LargePattern = 2000;

    public RegExpProgram(TranslatedPattern translated)
    {
        Translated = translated;
        // A large pattern (a Unicode property's classes) is compiled at once: matching dominates its cost.
        Regex = new TimedRegex(translated.Pattern, translated.Pattern.Length > LargePattern ? translated.Options | RegexOptions.Compiled : translated.Options);
        GroupNumbers = new int[translated.GroupCount + 1];
        for (var i = 1; i <= translated.GroupCount; i++)
        {
            GroupNumbers[i] = Regex.GroupNumberFromName("g" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    public TranslatedPattern Translated { get; }

    public TimedRegex Regex { get; private set; }

    public int[] GroupNumbers { get; }

    public int Uses { get; private set; }

    public bool HasNamedGroups => Translated.GroupNames.Any(name => name is not null);

    public Match Run(string input, int start, TimeSpan timeout)
    {
        if (++Uses == HotThreshold && Translated.Pattern.Length <= LargePattern)
        {
            Regex = new TimedRegex(Translated.Pattern, Translated.Options | RegexOptions.Compiled);
        }

        Regex.SetTimeout(timeout);
        return Regex.Match(input, start);
    }
}

/// <summary>RegExp, RegExp.prototype and the RegExp String Iterator (ECMAScript 2025, 22.2), on .NET's Regex (#1412).</summary>
internal sealed partial class Realm
{
    private const int RegExpCacheSize = 512;
    private readonly Dictionary<string, RegExpProgram> _regExpCache = new(StringComparer.Ordinal);

    public JsObject RegExpPrototype { get; private set; } = null!;

    private JsFunction RegExpConstructor { get; set; } = null!;

    private JsFunction RegExpExecFunction { get; set; } = null!;

    private JsObject RegExpStringIteratorPrototype { get; set; } = null!;

    /// <summary>RegExp.escape (TC39 proposal, stage 4): a pattern that matches the text literally, in any flags and context.</summary>
    private static string RegExpEscape(string text)
    {
        var escaped = new StringBuilder(text.Length * 2);
        for (var i = 0; i < text.Length; i++)
        {
            var c = (int)text[i];
            var pair = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
            if (pair)
            {
                c = char.ConvertToUtf32(text[i], text[i + 1]);
            }

            if (escaped.Length == 0 && (char.IsAsciiDigit((char)c) || char.IsAsciiLetter((char)c)) && c < 0x80)
            {
                escaped.Append(CultureInfo.InvariantCulture, $"\\x{c:x2}");
            }
            else if ("^$\\.*+?()[]{}|/".Contains((char)c) && c < 0x80)
            {
                escaped.Append('\\').Append((char)c);
            }
            else if (c is '\t' or '\n' or '\v' or '\f' or '\r')
            {
                escaped.Append(c switch { '\t' => "\\t", '\n' => "\\n", '\v' => "\\v", '\f' => "\\f", _ => "\\r" });
            }
            else if ((c < 0x80 && ",-=<>#&!%:;@~'`\"".Contains((char)c))
                || c is 0xFEFF or 0x2028 or 0x2029 || (c <= 0xFFFF && CharUnicodeInfo.GetUnicodeCategory((char)c) == UnicodeCategory.SpaceSeparator)
                || (!pair && char.IsSurrogate((char)c)))
            {
                escaped.Append(c <= 0xFF ? "\\x" + c.ToString("x2", CultureInfo.InvariantCulture) : "\\u" + c.ToString("x4", CultureInfo.InvariantCulture));
            }
            else if (pair)
            {
                escaped.Append(text, i, 2);
            }
            else
            {
                escaped.Append((char)c);
            }

            if (pair)
            {
                i++;
            }
        }

        return escaped.ToString();
    }

    private void SetUpRegExp()
    {
        var p = RegExpPrototype = new JsObject(ObjectPrototype);
        NativeFunction ctor = null!;
        ctor = Constructor("RegExp", 2, p,
            (_, a) => ConstructRegExp(A(a, 0), A(a, 1), null, ctor),
            (a, nt) => ConstructRegExp(A(a, 0), A(a, 1), nt, ctor));
        RegExpConstructor = ctor;
        Getter(ctor, JsSymbol.Species, "[Symbol.species]", t => t);
        SetUpLegacyRegExpStatics(ctor);
        Method(ctor, "escape", 1, (_, a) => A(a, 0) is string text ? RegExpEscape(text) : throw TypeError("RegExp.escape requires a string"));

        RegExpExecFunction = Method(p, "exec", 1, (t, a) => RegExpBuiltinExec(t as JsRegExp ?? throw TypeError("RegExp.prototype.exec called on incompatible receiver " + ToDisplay(t)), Operations.ToString(A(a, 0))));
        Method(p, "test", 1, (t, a) => RegExpExec(ThisObject(t, "test"), Operations.ToString(A(a, 0))) is not null);
        Method(p, "toString", 0, (t, _) =>
        {
            var r = ThisObject(t, "toString");
            return "/" + Operations.ToString(Get(r, "source")) + "/" + Operations.ToString(Get(r, "flags"));
        });
        Method(p, "compile", 2, (t, a) =>
        {
            var r = t as JsRegExp ?? throw TypeError("RegExp.prototype.compile called on incompatible receiver " + ToDisplay(t));
            if (!r.LegacyFeaturesEnabled)
            {
                throw TypeError("RegExp.prototype.compile called on a RegExp subclass instance");
            }

            if (A(a, 0) is JsRegExp pattern)
            {
                if (A(a, 1) is not Undefined)
                {
                    throw TypeError("Cannot supply flags when constructing one RegExp from another");
                }

                return RegExpInitialize(r, pattern.Source, pattern.Flags);
            }

            return RegExpInitialize(r, A(a, 0), A(a, 1));
        });

        Getter(p, "flags", "flags", t =>
        {
            var r = ThisObject(t, "flags");
            var builder = new StringBuilder();
            foreach (var (flag, name) in FlagNames)
            {
                if (ToBoolean(Get(r, name)))
                {
                    builder.Append(flag);
                }
            }

            return builder.ToString();
        });
        foreach (var (flag, name) in FlagNames)
        {
            Getter(p, name, name, t => t switch
            {
                JsRegExp r => r.Flags.Contains(flag, StringComparison.Ordinal) ? Operations.True : Operations.False,
                _ when ReferenceEquals(t, RegExpPrototype) => Undefined.Value,
                _ => throw TypeError($"RegExp.prototype.{name} getter called on non-RegExp object"),
            });
        }

        Getter(p, "source", "source", t => t switch
        {
            JsRegExp r => EscapeRegExpPattern(r.Source),
            _ when ReferenceEquals(t, RegExpPrototype) => "(?:)",
            _ => throw TypeError("RegExp.prototype.source getter called on non-RegExp object"),
        });

        SymbolMethod(p, JsSymbol.Match, "[Symbol.match]", 1, (t, a) => SymbolMatch(ThisObject(t, "@@match"), Operations.ToString(A(a, 0))));
        SymbolMethod(p, JsSymbol.MatchAll, "[Symbol.matchAll]", 1, (t, a) => SymbolMatchAll(ThisObject(t, "@@matchAll"), Operations.ToString(A(a, 0))));
        SymbolMethod(p, JsSymbol.Replace, "[Symbol.replace]", 2, (t, a) => SymbolReplace(ThisObject(t, "@@replace"), Operations.ToString(A(a, 0)), A(a, 1)));
        SymbolMethod(p, JsSymbol.Search, "[Symbol.search]", 1, (t, a) => SymbolSearch(ThisObject(t, "@@search"), Operations.ToString(A(a, 0))));
        SymbolMethod(p, JsSymbol.Split, "[Symbol.split]", 2, (t, a) => SymbolSplit(ThisObject(t, "@@split"), Operations.ToString(A(a, 0)), A(a, 1)));

        var iterator = RegExpStringIteratorPrototype = new JsObject(IteratorPrototype);
        Method(iterator, "next", 0, (t, _) =>
        {
            if (t is not RegExpStringIterator o)
            {
                throw TypeError("%RegExpStringIterator%.prototype.next called on incompatible receiver " + ToDisplay(t));
            }

            if (o.Done)
            {
                return IterResult(Undefined.Value, true);
            }

            var match = RegExpExec(o.Matcher, o.Text);
            if (match is null)
            {
                o.Done = true;
                return IterResult(Undefined.Value, true);
            }

            if (!o.Global)
            {
                o.Done = true;
                return IterResult(match, false);
            }

            if (Operations.ToString(Get(match, "0")).Length == 0)
            {
                var thisIndex = ToLength(Get(o.Matcher, "lastIndex"));
                Set(o.Matcher, "lastIndex", AdvanceStringIndex(o.Text, thisIndex, o.FullUnicode), true);
            }

            return IterResult(match, false);
        });
        iterator.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("RegExp String Iterator", PropertyFlags.Configurable));
    }

    private static readonly (char Flag, string Name)[] FlagNames =
    [
        ('d', "hasIndices"), ('g', "global"), ('i', "ignoreCase"), ('m', "multiline"), ('s', "dotAll"), ('u', "unicode"),
        ('v', "unicodeSets"), ('y', "sticky"),
    ];

    private static JsObject ThisObject(object thisValue, string method) =>
        thisValue as JsObject ?? throw TypeError($"RegExp.prototype.{method} called on incompatible receiver {ToDisplay(thisValue)}");

    /// <summary>The RegExp constructor (22.2.4.1), called (newTarget null) or constructed.</summary>
    private object ConstructRegExp(object pattern, object flags, JsFunction? newTarget, JsFunction ctor)
    {
        var patternIsRegExp = IsRegExp(pattern);
        if (newTarget is null)
        {
            newTarget = ctor;
            if (patternIsRegExp && flags is Undefined && SameValue(newTarget, Get(pattern, "constructor")))
            {
                return pattern;
            }
        }

        object p, f;
        if (pattern is JsRegExp regExp)
        {
            p = regExp.Source;
            f = flags is Undefined ? regExp.Flags : flags;
        }
        else if (patternIsRegExp)
        {
            p = Get(pattern, "source");
            f = flags is Undefined ? Get(pattern, "flags") : flags;
        }
        else
        {
            (p, f) = (pattern, flags);
        }

        var o = new JsRegExp(PrototypeFrom(newTarget, RegExpPrototype)) { LegacyFeaturesEnabled = ReferenceEquals(newTarget, ctor) };
        return RegExpInitialize(o, p, f);
    }

    /// <summary>RegExpInitialize (22.2.3.3): validates flags and pattern with the own parser's validator and translates.</summary>
    private JsRegExp RegExpInitialize(JsRegExp o, object pattern, object flags)
    {
        var p = pattern is Undefined ? string.Empty : Operations.ToString(pattern);
        var f = flags is Undefined ? string.Empty : Operations.ToString(flags);
        for (var i = 0; i < f.Length; i++)
        {
            if (!"dgimsuvy".Contains(f[i], StringComparison.Ordinal) || f.IndexOf(f[i], StringComparison.Ordinal) != i)
            {
                throw SyntaxError($"Invalid flags supplied to RegExp constructor '{f}'");
            }
        }

        var unicode = f.Contains('u', StringComparison.Ordinal);
        var sets = f.Contains('v', StringComparison.Ordinal);
        if (unicode && sets)
        {
            throw SyntaxError($"Invalid flags supplied to RegExp constructor '{f}'");
        }

        // A pattern the realm has a program of for the same flags was validated already (a literal by the parser, any other
        // by this check; String.prototype.split constructs a splitter on every call, #1636), so only a new one is validated.
        if (!_regExpCache.ContainsKey(f + "/" + p) && JavaScriptParser.ValidateRegExp(p, unicode, sets) is { } error)
        {
            throw SyntaxError($"Invalid regular expression: /{p}/{f}: {error}");
        }

        o.Program = RegExpProgramOf(p, f);
        o.Source = p;
        o.Flags = f;
        Set(o, "lastIndex", 0.0, true);
        return o;
    }

    /// <summary>A regular expression literal: a new RegExp object on every evaluation (13.2.7.3), the program cached.</summary>
    public JsRegExp RegExpLiteral(string pattern, string flags)
    {
        var o = new JsRegExp(RegExpPrototype) { Program = RegExpProgramOf(pattern, flags), Source = pattern, Flags = flags };
        return o;
    }

    private RegExpProgram RegExpProgramOf(string pattern, string flags)
    {
        var key = flags + "/" + pattern;
        if (_regExpCache.TryGetValue(key, out var program))
        {
            return program;
        }

        try
        {
            program = new RegExpProgram(RegExpTranslator.Translate(pattern, flags));
        }
        catch (RegExpTranslationException unsupported)
        {
            throw SyntaxError($"Invalid regular expression: /{pattern}/{flags}: {unsupported.Message}");
        }
        catch (InsufficientExecutionStackException)
        {
            throw SyntaxError($"Invalid regular expression: /{pattern}/{flags}: Maximum call stack size exceeded");
        }
        catch (ArgumentException translation)
        {
            throw SyntaxError($"Invalid regular expression: /{pattern}/{flags}: the own engine cannot translate it to .NET ({translation.Message})");
        }

        if (_regExpCache.Count >= RegExpCacheSize)
        {
            _regExpCache.Clear();
        }

        _regExpCache[key] = program;
        return program;
    }

    /// <summary>IsRegExp (7.2.6): @@match decides, else [[RegExpMatcher]].</summary>
    private static bool IsRegExp(object value)
    {
        if (value is not JsObject o)
        {
            return false;
        }

        var matcher = Get(o, JsSymbol.Match);
        return matcher is not Undefined ? ToBoolean(matcher) : o is JsRegExp;
    }

    private static string EscapeRegExpPattern(string source)
    {
        if (source.Length == 0)
        {
            return "(?:)";
        }

        var builder = new StringBuilder();
        var inClass = false;
        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            if (c == '\\' && i + 1 < source.Length)
            {
                builder.Append(c);
                c = source[++i];
            }
            else if (c == '[')
            {
                inClass = true;
            }
            else if (c == ']')
            {
                inClass = false;
            }
            else if (c == '/' && !inClass)
            {
                builder.Append('\\');
            }

            builder.Append(c switch
            {
                '\n' => builder.Length > 0 && builder[^1] == '\\' ? "n" : "\\n",
                '\r' => builder.Length > 0 && builder[^1] == '\\' ? "r" : "\\r",
                '\u2028' => builder.Length > 0 && builder[^1] == '\\' ? "u2028" : "\\u2028",
                '\u2029' => builder.Length > 0 && builder[^1] == '\\' ? "u2029" : "\\u2029",
                _ => c.ToString(),
            });
        }

        return builder.ToString();
    }

    private static double AdvanceStringIndex(string s, double index, bool unicode)
    {
        if (!unicode || index + 1 >= s.Length)
        {
            return index + 1;
        }

        var i = (int)index;
        return char.IsHighSurrogate(s[i]) && char.IsLowSurrogate(s[i + 1]) ? i + 2 : i + 1;
    }

    // ----- Matching -----

    /// <summary>RegExpExec (22.2.7.1): a user "exec" if there is one, else the built-in.</summary>
    private JsObject? RegExpExec(JsObject r, string s)
    {
        var exec = Get(r, "exec");
        if (exec is JsFunction function)
        {
            return function.Call(r, [s]) switch
            {
                JsObject result => result,
                null => null,
                _ => throw TypeError("The result of a RegExp exec method must be an object or null"),
            };
        }

        return RegExpBuiltinExec(r as JsRegExp ?? throw TypeError("RegExp exec method called on an incompatible receiver"), s) as JsObject;
    }

    /// <summary>The first slice of a match when the realm can be cancelled: the match is retried with doubled slices.</summary>
    private static readonly TimeSpan CancellationSlice = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// A match under the realm's limits: the rest of the script's time is the Regex match timeout, so catastrophic
    /// backtracking ends as the time limit. When the realm can be cancelled the match runs in slices (50 ms, then doubled,
    /// at most the rest of the time): after each slice that timed out the cancellation is checked and the match retried,
    /// so cancelling stops a catastrophic pattern too (a long match costs at most about twice its time).
    /// </summary>
    private Match RunRegex(RegExpProgram program, string s, int start)
    {
        var slice = _options.Cancellation.CanBeCanceled ? CancellationSlice : Regex.InfiniteMatchTimeout;
        while (true)
        {
            var remaining = _deadline == long.MaxValue
                ? Regex.InfiniteMatchTimeout
                : TimeSpan.FromMilliseconds(Math.Clamp((_deadline - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency, 1, int.MaxValue - 1));
            var timeout = slice == Regex.InfiniteMatchTimeout || (remaining != Regex.InfiniteMatchTimeout && remaining <= slice) ? remaining : slice;
            try
            {
                return program.Run(s, start, timeout);
            }
            catch (RegexMatchTimeoutException)
            {
                if (_options.Cancellation.IsCancellationRequested)
                {
                    throw new ScriptLimitException("The script was cancelled.");
                }

                if (timeout == remaining)
                {
                    throw new ScriptLimitException($"The script ran longer than {_options.Limits.Timeout!.Value.TotalSeconds:0.###} s and was stopped.");
                }

                slice = slice < TimeSpan.FromDays(1) ? slice * 2 : Regex.InfiniteMatchTimeout;
            }
        }
    }

    /// <summary>RegExpBuiltinExec (22.2.7.2).</summary>
    private object RegExpBuiltinExec(JsRegExp r, string s)
    {
        var lastIndex = ToLength(Get(r, "lastIndex"));
        var flags = r.Flags;
        var global = flags.Contains('g', StringComparison.Ordinal);
        var sticky = flags.Contains('y', StringComparison.Ordinal);
        if (!global && !sticky)
        {
            lastIndex = 0;
        }

        if (lastIndex > s.Length)
        {
            if (global || sticky)
            {
                Set(r, "lastIndex", 0.0, true);
            }

            return null!;
        }

        var match = RunRegex(r.Program, s, (int)lastIndex);
        if (!match.Success)
        {
            if (global || sticky)
            {
                Set(r, "lastIndex", 0.0, true);
            }

            return null!;
        }

        if (global || sticky)
        {
            Set(r, "lastIndex", (double)(match.Index + match.Length), true);
        }

        // UpdateLegacyRegExpStaticProperties or InvalidateLegacyRegExpStaticProperties, kept lazily: the match is read on access.
        (_legacyInput, _legacySubject, _legacyMatch, _legacyProgram) = r.LegacyFeaturesEnabled ? (s, s, match, r.Program) : (null, null, null, null);

        return MatchResult(r.Program, match, s, flags.Contains('d', StringComparison.Ordinal));
    }

    // ----- The legacy static properties (RegExp legacy features proposal, Annex B) -----

    /// <summary>[[RegExpInput]]; null ("empty") after a match of a subclass instance until input is set.</summary>
    private string? _legacyInput = string.Empty;

    /// <summary>The string of the last match, null ("empty") after a match of a subclass instance.</summary>
    private string? _legacySubject = string.Empty;

    /// <summary>The last match of an instance with legacy features, null before any; the other slots are read from it.</summary>
    private Match? _legacyMatch;

    private RegExpProgram? _legacyProgram;

    /// <summary>RegExp.input ($_), lastMatch ($&amp;), lastParen ($+), leftContext ($`), rightContext ($') and $1 to $9.</summary>
    private void SetUpLegacyRegExpStatics(JsFunction ctor)
    {
        var input = new NativeFunction(this, "get input", 0, (t, _) => LegacyStatic(t, _legacyInput is null, () => _legacyInput!));
        var setInput = new NativeFunction(this, "set input", 1, (t, a) =>
        {
            CheckLegacyReceiver(t);
            _legacyInput = Operations.ToString(A(a, 0));
            return Undefined.Value;
        });
        foreach (var name in (string[])["input", "$_"])
        {
            ctor.DefineOwn(name, new PropertySlot(Undefined.Value, PropertyFlags.Configurable | PropertyFlags.Accessor) { Getter = input, Setter = setInput });
        }

        foreach (var (name, alias, value) in new (string, string, Func<string>)[]
        {
            ("lastMatch", "$&", () => _legacyMatch?.Value ?? string.Empty),
            ("lastParen", "$+", () => _legacyProgram is { Translated.GroupCount: > 0 } program ? LegacyParen(program.Translated.GroupCount) : string.Empty),
            ("leftContext", "$`", () => _legacyMatch is { } m ? _legacySubject![..m.Index] : string.Empty),
            ("rightContext", "$'", () => _legacyMatch is { } m ? _legacySubject![(m.Index + m.Length)..] : string.Empty),
        })
        {
            var getter = new NativeFunction(this, "get " + name, 0, (t, _) => LegacyStatic(t, _legacySubject is null, value));
            ctor.DefineOwn(name, new PropertySlot(Undefined.Value, PropertyFlags.Configurable | PropertyFlags.Accessor) { Getter = getter });
            ctor.DefineOwn(alias, new PropertySlot(Undefined.Value, PropertyFlags.Configurable | PropertyFlags.Accessor) { Getter = getter });
        }

        for (var i = 1; i <= 9; i++)
        {
            var index = i;
            var getter = new NativeFunction(this, "get $" + i, 0, (t, _) => LegacyStatic(t, _legacySubject is null, () => LegacyParen(index)));
            ctor.DefineOwn("$" + i, new PropertySlot(Undefined.Value, PropertyFlags.Configurable | PropertyFlags.Accessor) { Getter = getter });
        }
    }

    /// <summary>The nth capture of the last match, the empty string for a group that did not take part or does not exist.</summary>
    private string LegacyParen(int n) =>
        _legacyMatch is { } m && _legacyProgram is { } program && n <= program.Translated.GroupCount && m.Groups[program.GroupNumbers[n]] is { Success: true } group
            ? group.Value
            : string.Empty;

    /// <summary>GetLegacyRegExpStaticProperty: only on %RegExp% itself, and a TypeError while the properties are invalidated.</summary>
    private object LegacyStatic(object thisValue, bool empty, Func<string> value)
    {
        CheckLegacyReceiver(thisValue);
        return empty ? throw TypeError("The RegExp legacy static properties are not available after a match of a RegExp subclass") : value();
    }

    private void CheckLegacyReceiver(object thisValue)
    {
        if (!ReferenceEquals(thisValue, RegExpConstructor))
        {
            throw TypeError("The RegExp legacy static accessors work only on RegExp itself");
        }
    }

    /// <summary>The match array: the match and the captures (undefined for groups that did not take part), index, input, groups, indices.</summary>
    private JsArray MatchResult(RegExpProgram program, Match match, string s, bool hasIndices)
    {
        var translated = program.Translated;
        var groups = new Group?[translated.GroupCount + 1];
        var items = new object[translated.GroupCount + 1];
        items[0] = match.Value;
        for (var i = 1; i <= translated.GroupCount; i++)
        {
            var group = match.Groups[program.GroupNumbers[i]];
            groups[i] = group.Success ? group : null;
            items[i] = group.Success ? group.Value : Undefined.Value;
        }

        var a = MakeArray(items);
        a.DefineOwn("index", new PropertySlot((double)match.Index, PropertyFlags.All));
        a.DefineOwn("input", new PropertySlot(s, PropertyFlags.All));
        object groupsObject = Undefined.Value;
        object indexGroups = Undefined.Value;
        if (program.HasNamedGroups)
        {
            var named = new JsObject(null);
            var namedIndices = new JsObject(null);
            for (var i = 1; i <= translated.GroupCount; i++)
            {
                if (translated.GroupNames[i] is not { } name || (named.GetOwn(name) is { } existing && existing.Value is not Undefined))
                {
                    continue;
                }

                named.DefineOwn(name, new PropertySlot(items[i], PropertyFlags.All));
                namedIndices.DefineOwn(name, new PropertySlot(IndexPair(groups[i]), PropertyFlags.All));
            }

            (groupsObject, indexGroups) = (named, namedIndices);
        }

        a.DefineOwn("groups", new PropertySlot(groupsObject, PropertyFlags.All));
        if (hasIndices)
        {
            var pairs = new object[translated.GroupCount + 1];
            pairs[0] = IndexPair(match);
            for (var i = 1; i <= translated.GroupCount; i++)
            {
                pairs[i] = IndexPair(groups[i]);
            }

            var indices = MakeArray(pairs);
            indices.DefineOwn("groups", new PropertySlot(indexGroups, PropertyFlags.All));
            a.DefineOwn("indices", new PropertySlot(indices, PropertyFlags.All));
        }

        return a;
    }

    private object IndexPair(Group? group) => group is null ? Undefined.Value : MakeArray([(double)group.Index, (double)(group.Index + group.Length)]);

    // ----- The Symbol-based protocol -----

    private object SymbolMatch(JsObject rx, string s)
    {
        var flags = Operations.ToString(Get(rx, "flags"));
        if (!flags.Contains('g', StringComparison.Ordinal))
        {
            return (object?)RegExpExec(rx, s) ?? null!;
        }

        var fullUnicode = flags.Contains('u', StringComparison.Ordinal) || flags.Contains('v', StringComparison.Ordinal);
        Set(rx, "lastIndex", 0.0, true);
        var found = new List<object>();
        while (true)
        {
            if (RegExpExec(rx, s) is not { } result)
            {
                return found.Count == 0 ? null! : MakeArray(found);
            }

            var matched = Operations.ToString(Get(result, "0"));
            found.Add(matched);
            if (matched.Length == 0)
            {
                var thisIndex = ToLength(Get(rx, "lastIndex"));
                Set(rx, "lastIndex", AdvanceStringIndex(s, thisIndex, fullUnicode), true);
            }
        }
    }

    private object SymbolMatchAll(JsObject r, string s)
    {
        var c = SpeciesConstructor(r);
        var flags = Operations.ToString(Get(r, "flags"));
        var matcher = (JsObject)Construct(c, [r, flags], "RegExp");
        var lastIndex = ToLength(Get(r, "lastIndex"));
        Set(matcher, "lastIndex", lastIndex, true);
        return new RegExpStringIterator(RegExpStringIteratorPrototype, matcher, s, flags.Contains('g', StringComparison.Ordinal),
            flags.Contains('u', StringComparison.Ordinal) || flags.Contains('v', StringComparison.Ordinal));
    }

    private object SymbolSearch(JsObject rx, string s)
    {
        var previous = Get(rx, "lastIndex");
        if (!SameValue(previous, 0.0))
        {
            Set(rx, "lastIndex", 0.0, true);
        }

        var result = RegExpExec(rx, s);
        if (!SameValue(Get(rx, "lastIndex"), previous))
        {
            Set(rx, "lastIndex", previous, true);
        }

        return result is null ? -1.0 : Get(result, "index");
    }

    private object SymbolReplace(JsObject rx, string s, object replaceValue)
    {
        var function = replaceValue as JsFunction;
        var template = function is null ? Operations.ToString(replaceValue) : string.Empty;
        var flags = Operations.ToString(Get(rx, "flags"));
        var global = flags.Contains('g', StringComparison.Ordinal);
        var fullUnicode = false;
        if (global)
        {
            fullUnicode = flags.Contains('u', StringComparison.Ordinal) || flags.Contains('v', StringComparison.Ordinal);
            Set(rx, "lastIndex", 0.0, true);
            // The built-in exec of a global RegExp without named groups (testharness.js escapes every assert's arguments
            // and its URL, #1636): the same matches without building and reading a result array per match.
            if (rx is JsRegExp { Program.HasNamedGroups: false } regExp && regExp.Flags.Contains('g', StringComparison.Ordinal)
                && !regExp.Flags.Contains('y', StringComparison.Ordinal) && ReferenceEquals(Get(rx, "exec"), RegExpExecFunction))
            {
                return ReplaceAllBuiltin(regExp, s, function, template, fullUnicode);
            }
        }

        var results = new List<JsObject>();
        while (RegExpExec(rx, s) is { } result)
        {
            results.Add(result);
            if (!global)
            {
                break;
            }

            if (Operations.ToString(Get(result, "0")).Length == 0)
            {
                var thisIndex = ToLength(Get(rx, "lastIndex"));
                Set(rx, "lastIndex", AdvanceStringIndex(s, thisIndex, fullUnicode), true);
            }
        }

        var accumulated = new StringBuilder();
        var nextSourcePosition = 0;
        foreach (var result in results)
        {
            var captureCount = (int)Math.Max(LengthOf(result) - 1, 0);
            var matched = Operations.ToString(Get(result, "0"));
            var position = (int)Math.Max(Math.Min(ToIntegerOrInfinity(Get(result, "index")), s.Length), 0);
            var captures = new List<object>();
            for (var n = 1; n <= captureCount; n++)
            {
                var capture = Get(result, Iteration.Index(n));
                captures.Add(capture is Undefined ? capture : Operations.ToString(capture));
            }

            var namedCaptures = Get(result, "groups");
            string replacement;
            if (function is not null)
            {
                var args = new List<object> { matched };
                args.AddRange(captures);
                args.Add((double)position);
                args.Add(s);
                if (namedCaptures is not Undefined)
                {
                    args.Add(namedCaptures);
                }

                replacement = Operations.ToString(function.Call(Undefined.Value, [.. args]));
            }
            else
            {
                if (namedCaptures is not Undefined)
                {
                    namedCaptures = ToObject(namedCaptures);
                }

                replacement = GetSubstitution(matched, s, position, captures, namedCaptures, template);
            }

            if (position >= nextSourcePosition)
            {
                accumulated.Append(s, nextSourcePosition, position - nextSourcePosition).Append(replacement);
                nextSourcePosition = position + matched.Length;
            }
        }

        if (nextSourcePosition >= s.Length)
        {
            return accumulated.ToString();
        }

        return accumulated.Append(s, nextSourcePosition, s.Length - nextSourcePosition).ToString();
    }

    /// <summary>
    /// RegExp.prototype[@@replace] for a global RegExp whose exec is the built-in one and that has no named groups: the
    /// steps of the spec's loop straight on the Regex. First every match (lastIndex after each, advanced past an empty one,
    /// 0 after the last, the legacy statics of the last match), then the replacement of each, as the spec orders them, so
    /// a replacer function sees the same state. lastIndex is a writable number here: the caller has just set it to 0.
    /// </summary>
    private string ReplaceAllBuiltin(JsRegExp r, string s, JsFunction? function, string template, bool fullUnicode)
    {
        var program = r.Program;
        var matches = new List<Match>();
        var lastIndex = 0.0;
        while (lastIndex <= s.Length)
        {
            var match = RunRegex(program, s, (int)lastIndex);
            if (!match.Success)
            {
                break;
            }

            matches.Add(match);
            lastIndex = match.Index + match.Length;
            if (match.Length == 0)
            {
                lastIndex = AdvanceStringIndex(s, lastIndex, fullUnicode);
            }
        }

        Set(r, "lastIndex", 0.0, true);
        if (matches.Count > 0)
        {
            (_legacyInput, _legacySubject, _legacyMatch, _legacyProgram) = r.LegacyFeaturesEnabled ? (s, s, matches[^1], program) : (null, null, null, null);
        }

        var groupCount = program.Translated.GroupCount;
        var accumulated = new StringBuilder();
        var nextSourcePosition = 0;
        foreach (var match in matches)
        {
            var captures = new List<object>(groupCount);
            for (var i = 1; i <= groupCount; i++)
            {
                var group = match.Groups[program.GroupNumbers[i]];
                captures.Add(group.Success ? group.Value : Undefined.Value);
            }

            string replacement;
            if (function is not null)
            {
                var args = new object[groupCount + 3];
                args[0] = match.Value;
                captures.CopyTo(args, 1);
                args[groupCount + 1] = (double)match.Index;
                args[groupCount + 2] = s;
                replacement = Operations.ToString(function.Call(Undefined.Value, args));
            }
            else
            {
                replacement = GetSubstitution(match.Value, s, match.Index, captures, Undefined.Value, template);
            }

            if (match.Index >= nextSourcePosition)
            {
                accumulated.Append(s, nextSourcePosition, match.Index - nextSourcePosition).Append(replacement);
                nextSourcePosition = match.Index + match.Length;
            }
        }

        return nextSourcePosition >= s.Length ? accumulated.ToString() : accumulated.Append(s, nextSourcePosition, s.Length - nextSourcePosition).ToString();
    }

    /// <summary>GetSubstitution (22.1.3.19.1): $$, $&amp;, $`, $', $n, $nn and $&lt;name&gt;.</summary>
    private static string GetSubstitution(string matched, string str, int position, List<object> captures, object namedCaptures, string template)
    {
        var result = new StringBuilder();
        var i = 0;
        while (i < template.Length)
        {
            var c = template[i];
            var next = i + 1 < template.Length ? template[i + 1] : '\0';
            if (c != '$' || i + 1 >= template.Length)
            {
                result.Append(c);
                i++;
                continue;
            }

            switch (next)
            {
                case '$':
                    result.Append('$');
                    i += 2;
                    continue;
                case '`':
                    result.Append(str, 0, position);
                    i += 2;
                    continue;
                case '&':
                    result.Append(matched);
                    i += 2;
                    continue;
                case '\'':
                    var tail = position + matched.Length;
                    if (tail < str.Length)
                    {
                        result.Append(str, tail, str.Length - tail);
                    }

                    i += 2;
                    continue;
            }

            if (char.IsAsciiDigit(next))
            {
                var digitCount = i + 2 < template.Length && char.IsAsciiDigit(template[i + 2]) ? 2 : 1;
                var index = int.Parse(template.AsSpan(i + 1, digitCount), System.Globalization.CultureInfo.InvariantCulture);
                if (index > captures.Count && digitCount == 2)
                {
                    digitCount = 1;
                    index = next - '0';
                }

                if (index >= 1 && index <= captures.Count)
                {
                    if (captures[index - 1] is string capture)
                    {
                        result.Append(capture);
                    }
                }
                else
                {
                    result.Append(template, i, 1 + digitCount);
                }

                i += 1 + digitCount;
                continue;
            }

            if (next == '<')
            {
                var gt = template.IndexOf('>', i);
                if (gt < 0 || namedCaptures is Undefined)
                {
                    result.Append("$<");
                    i += 2;
                    continue;
                }

                var capture = Get(namedCaptures, template[(i + 2)..gt]);
                if (capture is not Undefined)
                {
                    result.Append(Operations.ToString(capture));
                }

                i = gt + 1;
                continue;
            }

            result.Append('$');
            i++;
        }

        return result.ToString();
    }

    private object SymbolSplit(JsObject rx, string s, object limit)
    {
        var c = SpeciesConstructor(rx);
        var flags = Operations.ToString(Get(rx, "flags"));
        var unicodeMatching = flags.Contains('u', StringComparison.Ordinal) || flags.Contains('v', StringComparison.Ordinal);
        var newFlags = flags.Contains('y', StringComparison.Ordinal) ? flags : flags + "y";
        var splitter = (JsObject)Construct(c, [rx, newFlags], "RegExp");
        var parts = new List<object>();
        var lim = limit is Undefined ? uint.MaxValue : ToUint32(ToNumber(limit));
        if (lim == 0)
        {
            return MakeArray(parts);
        }

        if (s.Length == 0)
        {
            if (RegExpExec(splitter, s) is null)
            {
                parts.Add(s);
            }

            return MakeArray(parts);
        }

        // The built-in splitter with the built-in exec: search forward instead of a sticky match at every position (the
        // first position where the sticky match succeeds is where the forward search finds its match).
        var search = splitter is JsRegExp builtIn && ReferenceEquals(Get(splitter, "exec"), RegExpExecFunction) && !unicodeMatching
            ? RegExpProgramOf(builtIn.Source, builtIn.Flags.Replace("y", string.Empty, StringComparison.Ordinal).Replace("g", string.Empty, StringComparison.Ordinal))
            : null;
        var size = s.Length;
        var p = 0;
        var q = p;
        while (q < size)
        {
            JsObject? z;
            int e;
            if (search is not null)
            {
                var match = RunRegex(search, s, q);
                if (!match.Success)
                {
                    break;
                }

                q = match.Index;
                if (q >= size)
                {
                    break;
                }

                e = Math.Min(match.Index + match.Length, size);
                z = e == p ? null : MatchResult(search, match, s, false);
                if (z is null)
                {
                    q = (int)AdvanceStringIndex(s, q, unicodeMatching);
                    continue;
                }
            }
            else
            {
                Set(splitter, "lastIndex", (double)q, true);
                z = RegExpExec(splitter, s);
                if (z is null)
                {
                    q = (int)AdvanceStringIndex(s, q, unicodeMatching);
                    continue;
                }

                e = (int)Math.Min(ToLength(Get(splitter, "lastIndex")), size);
                if (e == p)
                {
                    q = (int)AdvanceStringIndex(s, q, unicodeMatching);
                    continue;
                }
            }

            parts.Add(s[p..q]);
            if (parts.Count == lim)
            {
                return MakeArray(parts);
            }

            p = e;
            var captureCount = (int)Math.Max(LengthOf(z) - 1, 0);
            for (var i = 1; i <= captureCount; i++)
            {
                parts.Add(Get(z, Iteration.Index(i)));
                if (parts.Count == lim)
                {
                    return MakeArray(parts);
                }
            }

            q = p;
        }

        parts.Add(s[p..size]);
        return MakeArray(parts);
    }

    /// <summary>SpeciesConstructor (7.3.22) with %RegExp% as the default.</summary>
    private object SpeciesConstructor(JsObject o)
    {
        var c = Get(o, "constructor");
        if (c is Undefined)
        {
            return RegExpConstructor;
        }

        if (c is not JsObject)
        {
            throw TypeError("object.constructor is not an object");
        }

        var species = Get(c, JsSymbol.Species);
        if (species is Undefined or null)
        {
            return RegExpConstructor;
        }

        if (species is JsFunction function && function.IsConstructor)
        {
            return function;
        }

        throw TypeError("object.constructor[Symbol.species] is not a constructor");
    }

    private sealed class RegExpStringIterator(JsObject prototype, JsObject matcher, string text, bool global, bool fullUnicode) : JsObject(prototype)
    {
        public JsObject Matcher { get; } = matcher;

        public string Text { get; } = text;

        public bool Global { get; } = global;

        public bool FullUnicode { get; } = fullUnicode;

        public bool Done { get; set; }
    }
}
