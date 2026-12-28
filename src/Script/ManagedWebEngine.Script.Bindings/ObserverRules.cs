using System.Globalization;
using System.Text.RegularExpressions;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The engine-neutral rules of the observers' arguments (#1475): the defaults and checks of MutationObserver.observe() and
/// IntersectionObserver's rootMargin and thresholds, over plain .NET values the engines read from their dictionaries.
/// </summary>
public static partial class ObserverRules
{
    /// <summary>
    /// The options of observe() with the DOM standard's defaults and checks (DOM 4.3.1, steps 1 to 6); a null member was not
    /// present in the dictionary. An invalid combination is a <see cref="BindingError"/> TypeError.
    /// </summary>
    public static MutationObserverOptions MutationOptions(bool childList, bool? attributes, bool? characterData, bool subtree,
        bool? attributeOldValue, bool? characterDataOldValue, IReadOnlyList<string>? attributeFilter)
    {
        const string Prefix = "Failed to execute 'observe' on 'MutationObserver': ";
        var observeAttributes = attributes ?? (attributeOldValue is not null || attributeFilter is not null);
        var observeCharacterData = characterData ?? characterDataOldValue is not null;
        if (!childList && !observeAttributes && !observeCharacterData)
        {
            throw BindingError.Type(Prefix + "The options object must set at least one of 'attributes', 'characterData', or 'childList' to true.");
        }

        if (attributeOldValue == true && !observeAttributes)
        {
            throw BindingError.Type(Prefix + "The options object may only set 'attributeOldValue' to true when 'attributes' is true or not present.");
        }

        if (attributeFilter is not null && !observeAttributes)
        {
            throw BindingError.Type(Prefix + "The options object may only set 'attributeFilter' when 'attributes' is true or not present.");
        }

        if (characterDataOldValue == true && !observeCharacterData)
        {
            throw BindingError.Type(Prefix + "The options object may only set 'characterDataOldValue' to true when 'characterData' is true or not present.");
        }

        return new MutationObserverOptions(childList, observeAttributes, observeCharacterData, subtree, attributeOldValue == true,
            characterDataOldValue == true, attributeFilter);
    }

    /// <summary>
    /// rootMargin (Intersection Observer 3.2): one to four lengths in px or %, as the CSS margin shorthand, as top, right,
    /// bottom and left. Anything else is the SyntaxError DOMException.
    /// </summary>
    public static (double Value, bool Percent)[] RootMargin(string text)
    {
        var parts = text.Split((char[])[' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 4)
        {
            throw new DomException("SyntaxError", "Failed to construct 'IntersectionObserver': Extra text found at the end of rootMargin.");
        }

        var values = (parts.Length == 0 ? ["0px"] : parts).Select(part =>
        {
            if (part == "0")
            {
                return (0.0, false);
            }

            var match = MarginLength().Match(part);
            return match.Success
                ? (double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), match.Groups[2].Value == "%")
                : throw new DomException("SyntaxError", "Failed to construct 'IntersectionObserver': rootMargin must be specified in pixels or percent.");
        }).ToArray();
        var top = values[0];
        var right = values.Length > 1 ? values[1] : top;
        var bottom = values.Length > 2 ? values[2] : top;
        var left = values.Length > 3 ? values[3] : right;
        return [top, right, bottom, left];
    }

    /// <summary>rootMargin as the observer's rootMargin attribute shows it: "10px 5% 10px 5%".</summary>
    public static string RootMarginText(IEnumerable<(double Value, bool Percent)> margin) =>
        string.Join(" ", margin.Select(length => length.Value.ToString(CultureInfo.InvariantCulture) + (length.Percent ? "%" : "px")));

    /// <summary>The thresholds, sorted; none is [0]; a value outside 0 to 1 is a <see cref="BindingError"/> RangeError.</summary>
    public static double[] Thresholds(IReadOnlyList<double> values)
    {
        if (values.Any(value => !(value >= 0 && value <= 1)))
        {
            throw BindingError.Range("Failed to construct 'IntersectionObserver': Threshold values must be numbers between 0 and 1");
        }

        return values.Count == 0 ? [0] : [.. values.Order()];
    }

    [GeneratedRegex(@"^(-?(?:\d+\.?\d*|\.\d+))(px|%)$", RegexOptions.CultureInvariant)]
    private static partial Regex MarginLength();
}
