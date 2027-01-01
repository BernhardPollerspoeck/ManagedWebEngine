using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Layout;

/// <summary>The kinds of form control widgets and the attributes layout and paint read from them.</summary>
internal enum FormControlKind : byte { None, TextField, Checkbox, Radio, Button, Hidden, DropDown, ListBox, TextArea, File, Meter }

internal static class FormControls
{
    /// <summary>The widget kind of an element; None for elements that are no widget (button is laid out by its content).</summary>
    public static FormControlKind KindOf(Element element)
    {
        if (!element.IsHtml)
        {
            return FormControlKind.None;
        }

        switch (element.LocalName)
        {
            case HtmlNames.Input:
                return InputType(element) switch
                {
                    "hidden" => FormControlKind.Hidden,
                    "checkbox" => FormControlKind.Checkbox,
                    "radio" => FormControlKind.Radio,
                    "submit" or "reset" or "button" => FormControlKind.Button,
                    "file" => FormControlKind.File,
                    // text, password, email, url, search, tel, number, the pickers and unknown types are text-like.
                    _ => FormControlKind.TextField,
                };
            case HtmlNames.Select:
                return element.HasAttribute(AttributeNames.Multiple) || PositiveInt(element, AttributeNames.Size, 1) > 1
                    ? FormControlKind.ListBox
                    : FormControlKind.DropDown;
            case HtmlNames.Textarea:
                return FormControlKind.TextArea;
            case HtmlNames.Meter:
                return FormControlKind.Meter;
            default:
                return FormControlKind.None;
        }
    }

    /// <summary>The type attribute, ASCII lower case and trimmed; "text" when missing.</summary>
    public static string InputType(Element element) =>
        (element.GetAttribute(AttributeNames.Type) ?? "text").Trim().ToLowerInvariant();

    /// <summary>A positive integer attribute (size, cols, rows); the default when missing, invalid or not positive.</summary>
    public static int PositiveInt(Element element, string attribute, int fallback) =>
        int.TryParse(element.GetAttribute(attribute)?.Trim(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : fallback;

    /// <summary>Whether the widget look is drawn (appearance: auto).</summary>
    public static bool HasWidgetLook(ComputedStyle style) => style.Appearance == Appearance.Auto;
}
