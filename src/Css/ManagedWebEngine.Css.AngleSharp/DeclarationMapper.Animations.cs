using System.Globalization;
using System.Text.RegularExpressions;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// The transition and animation properties (CSS Transitions 1, CSS Animations 1, CSS Easing 1; ticket #1184). AngleSharp's
/// own declarations for them are taken out of its declaration factory, so they arrive with their text and are parsed here:
/// every longhand is a comma-separated <see cref="CssList"/> (also with one item) of <see cref="CssTime"/>,
/// <see cref="CssEasing"/>, <see cref="CssIdent"/>, <see cref="CssNumber"/> and <see cref="CssKeyword"/>; the shorthands
/// transition and animation set all their longhands. An invalid entry drops the whole declaration.
/// </summary>
internal static partial class DeclarationMapper
{
    /// <summary>The names AngleSharp must not parse itself (see <see cref="AngleSharpCssParser"/>).</summary>
    internal static readonly string[] AnimationPropertyNames =
    [
        "transition", "transition-property", "transition-duration", "transition-timing-function", "transition-delay",
        "animation", "animation-name", "animation-duration", "animation-timing-function", "animation-iteration-count",
        "animation-direction", "animation-fill-mode", "animation-play-state", "animation-delay",
    ];

    private static readonly PropertyId[] TransitionLonghands =
    [
        PropertyId.TransitionProperty, PropertyId.TransitionDuration, PropertyId.TransitionTimingFunction, PropertyId.TransitionDelay,
    ];

    private static readonly PropertyId[] AnimationLonghands =
    [
        PropertyId.AnimationName, PropertyId.AnimationDuration, PropertyId.AnimationTimingFunction, PropertyId.AnimationIterationCount,
        PropertyId.AnimationDirection, PropertyId.AnimationFillMode, PropertyId.AnimationPlayState, PropertyId.AnimationDelay,
    ];

    private static readonly Dictionary<string, PropertyId> AnimationProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        ["transition-property"] = PropertyId.TransitionProperty,
        ["transition-duration"] = PropertyId.TransitionDuration,
        ["transition-timing-function"] = PropertyId.TransitionTimingFunction,
        ["transition-delay"] = PropertyId.TransitionDelay,
        ["animation-name"] = PropertyId.AnimationName,
        ["animation-duration"] = PropertyId.AnimationDuration,
        ["animation-timing-function"] = PropertyId.AnimationTimingFunction,
        ["animation-iteration-count"] = PropertyId.AnimationIterationCount,
        ["animation-direction"] = PropertyId.AnimationDirection,
        ["animation-fill-mode"] = PropertyId.AnimationFillMode,
        ["animation-play-state"] = PropertyId.AnimationPlayState,
        ["animation-delay"] = PropertyId.AnimationDelay,
    };

    private static readonly CssKeyword NoneKeyword = new(Keyword.None);

    // The transition shorthand: [ none | <single-transition-property> ] || <time> || <easing-function> || <time>, per entry.
    private static void AddTransition(List<Declaration> result, string text, bool important)
    {
        if (WideKeyword(text) is { } wide)
        {
            result.AddRange(TransitionLonghands.Select(id => new Declaration(id, wide, important)));
            return;
        }

        var entries = SplitTopLevel(Normalize(text), ',');
        if (entries.Count == 0)
        {
            return;
        }

        var properties = new List<CssValue>();
        var durations = new List<CssValue>();
        var easings = new List<CssValue>();
        var delays = new List<CssValue>();
        foreach (var entry in entries)
        {
            CssValue? property = null, duration = null, easing = null, delay = null;
            foreach (var token in SplitTopLevel(entry))
            {
                if (Time(token) is { } time)
                {
                    if (duration is null)
                    {
                        duration = time;
                    }
                    else if (delay is null)
                    {
                        delay = time;
                    }
                    else
                    {
                        return;
                    }
                }
                else if (easing is null && Easing(token) is { } function)
                {
                    easing = function;
                }
                else if (property is null && TransitionPropertyName(token) is { } name)
                {
                    property = name;
                }
                else
                {
                    return;
                }
            }

            // none is only valid as the sole entry.
            if (property == NoneKeyword && entries.Count > 1)
            {
                return;
            }

            properties.Add(property ?? new CssIdent("all"));
            durations.Add(duration ?? new CssTime(0));
            easings.Add(easing ?? new CssEasing(EasingFunction.Ease));
            delays.Add(delay ?? new CssTime(0));
        }

        result.Add(new Declaration(PropertyId.TransitionProperty, properties[0] == NoneKeyword ? List([NoneKeyword]) : List(properties), important));
        result.Add(new Declaration(PropertyId.TransitionDuration, List(durations), important));
        result.Add(new Declaration(PropertyId.TransitionTimingFunction, List(easings), important));
        result.Add(new Declaration(PropertyId.TransitionDelay, List(delays), important));
    }

    // The animation shorthand: <time> || <easing-function> || <time> || <iteration-count> || <direction> || <fill-mode>
    // || <play-state> || [ none | <keyframes-name> ], per entry. A keyword of the other parts wins over a name of the same
    // spelling as long as that part is still free (CSS Animations 1, §4.10).
    private static void AddAnimation(List<Declaration> result, string text, bool important)
    {
        if (WideKeyword(text) is { } wide)
        {
            result.AddRange(AnimationLonghands.Select(id => new Declaration(id, wide, important)));
            return;
        }

        var entries = SplitTopLevel(Normalize(text), ',');
        if (entries.Count == 0)
        {
            return;
        }

        var lists = AnimationLonghands.Select(_ => new List<CssValue>()).ToArray();
        foreach (var entry in entries)
        {
            CssValue? name = null, duration = null, easing = null, count = null, direction = null, fill = null, state = null, delay = null;
            foreach (var token in SplitTopLevel(entry))
            {
                if (Time(token) is { } time)
                {
                    if (duration is null)
                    {
                        duration = time;
                    }
                    else if (delay is null)
                    {
                        delay = time;
                    }
                    else
                    {
                        return;
                    }
                }
                else if (easing is null && Easing(token) is { } function)
                {
                    easing = function;
                }
                else if (count is null && IterationCount(token) is { } iterations)
                {
                    count = iterations;
                }
                else if (direction is null && Direction(token) is { } dir)
                {
                    direction = dir;
                }
                else if (fill is null && FillMode(token) is { } fillMode)
                {
                    fill = fillMode;
                }
                else if (state is null && PlayState(token) is { } playState)
                {
                    state = playState;
                }
                else if (name is null && KeyframesName(token) is { } keyframes)
                {
                    name = keyframes;
                }
                else
                {
                    return;
                }
            }

            lists[0].Add(name ?? NoneKeyword);
            lists[1].Add(duration ?? new CssTime(0));
            lists[2].Add(easing ?? new CssEasing(EasingFunction.Ease));
            lists[3].Add(count ?? new CssNumber(1));
            lists[4].Add(direction ?? new CssKeyword(Keyword.Normal));
            lists[5].Add(fill ?? NoneKeyword);
            lists[6].Add(state ?? new CssKeyword(Keyword.Running));
            lists[7].Add(delay ?? new CssTime(0));
        }

        for (var i = 0; i < AnimationLonghands.Length; i++)
        {
            result.Add(new Declaration(AnimationLonghands[i], List(lists[i]), important));
        }
    }

    /// <summary>The value of one transition or animation longhand, or null if it is invalid.</summary>
    private static CssValue? MapAnimationLonghand(PropertyId id, string text)
    {
        if (WideKeyword(text) is { } wide)
        {
            return wide;
        }

        var entries = SplitTopLevel(Normalize(text), ',');
        if (entries.Count == 0)
        {
            return null;
        }

        var items = new List<CssValue>(entries.Count);
        foreach (var entry in entries)
        {
            CssValue? item = id switch
            {
                PropertyId.TransitionProperty => TransitionPropertyName(entry),
                PropertyId.TransitionDuration or PropertyId.AnimationDuration => Time(entry) is { Milliseconds: >= 0 } duration ? duration : null,
                PropertyId.TransitionDelay or PropertyId.AnimationDelay => Time(entry),
                PropertyId.TransitionTimingFunction or PropertyId.AnimationTimingFunction => Easing(entry),
                PropertyId.AnimationName => KeyframesName(entry),
                PropertyId.AnimationIterationCount => IterationCount(entry),
                PropertyId.AnimationDirection => Direction(entry),
                PropertyId.AnimationFillMode => FillMode(entry),
                PropertyId.AnimationPlayState => PlayState(entry),
                _ => null,
            };
            if (item is null)
            {
                return null;
            }

            items.Add(item);
        }

        // transition-property: none only alone.
        if (id == PropertyId.TransitionProperty && items.Count > 1 && items.Contains(NoneKeyword))
        {
            return null;
        }

        return List(items);
    }

    private static CssList List(List<CssValue> items) => new(items, ListSeparator.Comma);

    private static string Normalize(string text) => WhitespaceRun().Replace(text.Trim(), " ");

    /// <summary>A time: a number with s or ms (case-insensitive), in milliseconds.</summary>
    private static CssTime? Time(string token)
    {
        var lower = token.ToLowerInvariant();
        var (number, factor) = lower.EndsWith("ms", StringComparison.Ordinal) ? (lower[..^2], 1f)
            : lower.EndsWith('s') ? (lower[..^1], 1000f)
            : (null, 0f);
        return number is { Length: > 0 } && char.IsAsciiDigit(number[^1])
            && float.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value)
            ? new CssTime(value * factor)
            : null;
    }

    /// <summary>An easing function: a keyword, cubic-bezier() or steps().</summary>
    private static CssEasing? Easing(string token)
    {
        var lower = token.ToLowerInvariant();
        EasingFunction? function = lower switch
        {
            "linear" => EasingFunction.Linear,
            "ease" => EasingFunction.Ease,
            "ease-in" => EasingFunction.EaseIn,
            "ease-out" => EasingFunction.EaseOut,
            "ease-in-out" => EasingFunction.EaseInOut,
            "step-start" => EasingFunction.StepStart,
            "step-end" => EasingFunction.StepEnd,
            _ when lower.StartsWith("cubic-bezier(", StringComparison.Ordinal) && lower.EndsWith(')') => CubicBezier(lower[13..^1]),
            _ when lower.StartsWith("steps(", StringComparison.Ordinal) && lower.EndsWith(')') => Steps(lower[6..^1]),
            _ => null,
        };
        return function is null ? null : new CssEasing(function);
    }

    private static CubicBezierEasing? CubicBezier(string arguments)
    {
        var parts = arguments.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 4)
        {
            return null;
        }

        var numbers = new float[4];
        for (var i = 0; i < 4; i++)
        {
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]) || !float.IsFinite(numbers[i]))
            {
                return null;
            }
        }

        // The x coordinates must lie in [0, 1].
        return numbers[0] is >= 0 and <= 1 && numbers[2] is >= 0 and <= 1
            ? new CubicBezierEasing(numbers[0], numbers[1], numbers[2], numbers[3])
            : null;
    }

    private static StepsEasing? Steps(string arguments)
    {
        var parts = arguments.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var steps))
        {
            return null;
        }

        StepPosition? position = parts.Length == 1 ? StepPosition.JumpEnd : parts[1] switch
        {
            "jump-start" or "start" => StepPosition.JumpStart,
            "jump-end" or "end" => StepPosition.JumpEnd,
            "jump-none" => StepPosition.JumpNone,
            "jump-both" => StepPosition.JumpBoth,
            _ => null,
        };
        var minimum = position == StepPosition.JumpNone ? 2 : 1;
        return position is { } p && steps >= minimum ? new StepsEasing(steps, p) : null;
    }

    // none, all or a property name (lower case); the CSS-wide keywords and default are not names.
    private static CssValue? TransitionPropertyName(string token)
    {
        if (!IsIdent(token))
        {
            return null;
        }

        var lower = token.ToLowerInvariant();
        return lower switch
        {
            "none" => NoneKeyword,
            "initial" or "inherit" or "unset" or "default" or "revert" or "revert-layer" => null,
            _ => new CssIdent(lower),
        };
    }

    // none or a <custom-ident> (case-sensitive) or a string.
    private static CssValue? KeyframesName(string token)
    {
        if (token.Length >= 2 && token[0] is '"' or '\'' && token[^1] == token[0])
        {
            return token.Length > 2 ? new CssIdent(token[1..^1]) : null;
        }

        if (!IsIdent(token))
        {
            return null;
        }

        return token.ToLowerInvariant() switch
        {
            "none" => NoneKeyword,
            "initial" or "inherit" or "unset" or "default" or "revert" or "revert-layer" => null,
            _ => new CssIdent(token),
        };
    }

    private static CssValue? IterationCount(string token)
    {
        if (token.Equals("infinite", StringComparison.OrdinalIgnoreCase))
        {
            return new CssKeyword(Keyword.Infinite);
        }

        return token.Length > 0 && (char.IsAsciiDigit(token[0]) || token[0] == '.')
            && float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var count) && float.IsFinite(count) && count >= 0
            ? new CssNumber(count)
            : null;
    }

    private static CssKeyword? Direction(string token) => token.ToLowerInvariant() switch
    {
        "normal" => new CssKeyword(Keyword.Normal),
        "reverse" => new CssKeyword(Keyword.Reverse),
        "alternate" => new CssKeyword(Keyword.Alternate),
        "alternate-reverse" => new CssKeyword(Keyword.AlternateReverse),
        _ => null,
    };

    private static CssKeyword? FillMode(string token) => token.ToLowerInvariant() switch
    {
        "none" => NoneKeyword,
        "forwards" => new CssKeyword(Keyword.Forwards),
        "backwards" => new CssKeyword(Keyword.Backwards),
        "both" => new CssKeyword(Keyword.Both),
        _ => null,
    };

    private static CssKeyword? PlayState(string token) => token.ToLowerInvariant() switch
    {
        "running" => new CssKeyword(Keyword.Running),
        "paused" => new CssKeyword(Keyword.Paused),
        _ => null,
    };

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRun();
}
