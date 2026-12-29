using System.Globalization;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The focus steps that both engines' bindings call (#1571): document.activeElement (HTML 6.6.5) and tabIndex, focus() and
/// blur() of HTMLOrSVGElement (HTML 6.6.3 and 6.6.4; Blazor focuses the heading after each navigation, #1258), through the
/// engine's focus hooks of the document.
/// </summary>
public static class FocusOperations
{
    /// <summary>
    /// The engine's focused element retargeted against the document (a focused element in a shadow tree shows as its host),
    /// otherwise the body, or the document element without one.
    /// </summary>
    public static Element? ActiveElement(Document document)
    {
        if (document.FocusedElement?.Invoke() is { } focused)
        {
            Node node = focused;
            while (node.GetRootNode() is ShadowRoot shadow)
            {
                node = shadow.Host;
            }

            if (node.GetRootNode() == document)
            {
                return (Element)node;
            }
        }

        return document.Body ?? document.DocumentElement;
    }

    /// <summary>The tabindex attribute as an integer; without a valid one 0 for an element that can take the focus, else -1.</summary>
    public static int TabIndex(Element element)
    {
        if (ParseHtmlInteger(element.GetAttribute("tabindex")) is { } index)
        {
            return index;
        }

        return element.NodeDocument.IsFocusable?.Invoke(element) == true ? 0 : -1;
    }

    /// <summary>Sets the tabindex attribute to the integer.</summary>
    public static void SetTabIndex(Element element, int value) => element.SetAttribute("tabindex", value.ToString(CultureInfo.InvariantCulture));

    /// <summary>focus(): moves the focus to a connected element that can take it and does not have it yet; otherwise nothing.</summary>
    public static void Focus(Element element)
    {
        var document = element.NodeDocument;
        if (element.IsConnected && document.IsFocusable?.Invoke(element) == true && document.FocusedElement?.Invoke() != element)
        {
            document.FocusRequested?.Invoke(element);
        }
    }

    /// <summary>blur(): takes the focus only from the focused element, back to the document.</summary>
    public static void Blur(Element element)
    {
        if (element.NodeDocument.FocusedElement?.Invoke() == element)
        {
            element.NodeDocument.FocusRequested?.Invoke(null);
        }
    }

    /// <summary>The rules for parsing integers (HTML 2.3.4.1): leading whitespace, a sign, digits; null without digits.</summary>
    private static int? ParseHtmlInteger(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.AsSpan().TrimStart(" \t\n\f\r");
        var negative = text.Length > 0 && text[0] == '-';
        if (text.Length > 0 && text[0] is '-' or '+')
        {
            text = text[1..];
        }

        var digits = 0;
        while (digits < text.Length && char.IsAsciiDigit(text[digits]))
        {
            digits++;
        }

        if (digits == 0 || !long.TryParse(text[..digits], NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }

        number = negative ? -number : number;
        return number is >= int.MinValue and <= int.MaxValue ? (int)number : null;
    }
}
