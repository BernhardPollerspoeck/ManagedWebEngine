namespace ManagedWebEngine.Css;

/// <summary>One item of a computed content value (CSS Generated Content 3, §1; #1237).</summary>
public abstract record ContentItem;

/// <summary>A string.</summary>
public sealed record ContentString(string Text) : ContentItem;

/// <summary>counter(name, style), or counters(name, separator, style) when <paramref name="Separator"/> is not null.</summary>
public sealed record CounterContent(string Name, string? Separator, ListStyleType Style) : ContentItem;

/// <summary>open-quote, close-quote, no-open-quote, no-close-quote.</summary>
public sealed record QuoteContent(QuoteKind Kind) : ContentItem;

public enum QuoteKind : byte { Open, Close, NoOpen, NoClose }

/// <summary>
/// One counter of counter-reset, counter-increment or counter-set (CSS Lists 3, §4): the name and its value (as written,
/// or the property's default: 0 for reset and set, 1 for increment). <see cref="Reversed"/> is reversed(name) of
/// counter-reset; its <see cref="Value"/> is null when no value is written (the initial value is then counted).
/// </summary>
public sealed record CounterChange(string Name, int? Value, bool Reversed = false);
