using System.Globalization;
using System.Text.RegularExpressions;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Dom;

/// <summary>
/// The form control facts that both Core (activation, submission, constraint validation) and the style engine's form
/// pseudo-classes (:disabled, :checked, :valid, :in-range, ... of #1234) need, read from the attributes and
/// <see cref="Element.FormState"/> without changing anything: input types, disabledness, form owner, radio button groups,
/// options and the static constraint validation of #1180 (required, pattern, min/max/step, minlength/maxlength, email,
/// url, number).
/// </summary>
public static class FormValidation
{
    // HTML 4.10.5: the input types edited as one line of text. A missing or unknown type is the text state.
    private static readonly HashSet<string> NonTextTypes = new(StringComparer.Ordinal)
    {
        "hidden", "checkbox", "radio", "submit", "reset", "button", "image", "file", "color", "range", "date", "time",
        "datetime-local", "month", "week",
    };

    /// <summary>The type attribute of an input, trimmed and in lower case; "text" without one.</summary>
    public static string InputType(Element element) => (element.GetAttribute("type") ?? "text").Trim().ToLowerInvariant();

    private static bool IsInput(Element element, string type) => element.LocalName == "input" && InputType(element) == type;

    public static bool IsCheckbox(Element element) => element.IsHtml && IsInput(element, "checkbox");

    public static bool IsRadio(Element element) => element.IsHtml && IsInput(element, "radio");

    public static bool IsSelect(Element element) => element.IsHtml && element.LocalName == "select";

    /// <summary>An input edited as one line of text, or a textarea.</summary>
    public static bool IsTextControl(Element element) =>
        element.IsHtml && (element.LocalName == "textarea"
            || (element.LocalName == "input" && !NonTextTypes.Contains(InputType(element))));

    /// <summary>
    /// A form-associated custom element (HTML 4.13.7, #1307): an autonomous custom element whose definition is
    /// form-associated, while its constructor runs for an upgrade and once it ran.
    /// </summary>
    public static bool IsFormAssociatedCustomElement(Element element) =>
        element.Internals is { FormAssociated: true }
        && element.CustomElementState is CustomElementState.Custom or CustomElementState.Precustomized;

    /// <summary>A select shown as a drop-down box: neither multiple nor a size above 1.</summary>
    public static bool IsDropDown(Element select) => !select.HasAttribute("multiple")
        && !(int.TryParse(select.GetAttribute("size")?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size > 1);

    /// <summary>
    /// Disabled (HTML 4.10.18.5): the disabled attribute, or a disabled fieldset around it (outside the fieldset's first legend);
    /// an option also through its disabled optgroup.
    /// </summary>
    public static bool IsDisabled(Element element)
    {
        if (element.HasAttribute("disabled"))
        {
            return true;
        }

        if (element.LocalName == "option")
        {
            return element.ParentElement is { LocalName: "optgroup" } group && group.HasAttribute("disabled");
        }

        Element? child = element;
        for (var ancestor = element.ParentElement; ancestor is not null; child = ancestor, ancestor = ancestor.ParentElement)
        {
            if (ancestor.LocalName == "fieldset" && ancestor.HasAttribute("disabled")
                && !(child.LocalName == "legend" && FirstLegend(ancestor) == child))
            {
                return true;
            }
        }

        return false;
    }

    private static Element? FirstLegend(Element fieldset)
    {
        for (var child = fieldset.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (child.LocalName == "legend")
            {
                return child;
            }
        }

        return null;
    }

    /// <summary>
    /// The form owner (HTML 4.10.17.3): the form the form attribute names by id (only while the control is connected), else the
    /// nearest form ancestor.
    /// </summary>
    public static Element? FormOwner(Element control)
    {
        if (control.GetAttribute("form") is { } id)
        {
            return id.Length > 0 && control.IsConnected && FindById(control.NodeDocument, id) is { LocalName: "form" } named ? named : null;
        }

        for (var ancestor = control.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            if (ancestor.IsHtml && ancestor.LocalName == "form")
            {
                return ancestor;
            }
        }

        return null;
    }

    public static Element? FindById(Document document, string id) =>
        Descendants(document).FirstOrDefault(e => e.GetAttribute("id") == id);

    /// <summary>The elements below <paramref name="root"/> in tree order.</summary>
    public static IEnumerable<Element> Descendants(Node root)
    {
        for (var node = root.FirstChild; node is not null; node = Next(node, root))
        {
            if (node is Element element)
            {
                yield return element;
            }
        }
    }

    private static Node? Next(Node node, Node root)
    {
        if (node.FirstChild is { } child)
        {
            return child;
        }

        for (var current = node; current != root; current = current.ParentNode!)
        {
            if (current.NextSibling is { } sibling)
            {
                return sibling;
            }
        }

        return null;
    }

    /// <summary>The control a label labels (HTML 4.10.4): the element its for attribute names, else its first labelable descendant.</summary>
    public static Element? LabeledControl(Element label)
    {
        if (label.GetAttribute("for") is { } id)
        {
            return FindById(label.NodeDocument, id) is { } target && IsLabelable(target) ? target : null;
        }

        return Descendants(label).FirstOrDefault(IsLabelable);
    }

    /// <summary>A labelable element: button, input other than hidden, select, textarea and form-associated custom elements (#1307).</summary>
    public static bool IsLabelable(Element element) => element.IsHtml
        && (element.LocalName is "select" or "textarea" or "button" || element.LocalName == "input" && InputType(element) != "hidden"
            || IsFormAssociatedCustomElement(element));

    /// <summary>The radio button group (HTML 4.10.5.1.18): radio buttons with the same non-empty name and form owner.</summary>
    public static List<Element> RadioGroup(Element radio)
    {
        var name = radio.GetAttribute("name");
        if (string.IsNullOrEmpty(name))
        {
            return [radio];
        }

        var owner = FormOwner(radio);
        return [.. Descendants(radio.NodeDocument).Where(e => IsRadio(e) && e.GetAttribute("name") == name && FormOwner(e) == owner)];
    }

    /// <summary>The options of a select in tree order (its option children and those of its optgroup children).</summary>
    public static List<Element> Options(Element select)
    {
        var result = new List<Element>();
        for (var child = select.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (child.LocalName == "option")
            {
                result.Add(child);
            }
            else if (child.LocalName == "optgroup")
            {
                for (var option = child.FirstElementChild; option is not null; option = option.NextElementSibling)
                {
                    if (option.LocalName == "option")
                    {
                        result.Add(option);
                    }
                }
            }
        }

        return result;
    }

    public static string OptionValue(Element option) => option.GetAttribute("value") ?? CollapseWhiteSpace(option.TextContent ?? string.Empty);

    private static string CollapseWhiteSpace(string text) =>
        string.Join(' ', text.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// The current value of a text control: its state's value once Core created it, else the value attribute without line
    /// breaks or the textarea's text with normalised line breaks.
    /// </summary>
    public static string ValueOf(Element control) => control.FormState?.Value ?? (control.LocalName == "textarea"
        ? (control.TextContent ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n')
        : (control.GetAttribute("value") ?? string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty));

    /// <summary>The message of the first constraint the control breaks, null if it is valid or barred from validation.</summary>
    public static string? ValidationMessage(Element control)
    {
        if (IsDisabled(control) || control.HasAttribute("readonly") && control.LocalName != "select")
        {
            return null;
        }

        // A form-associated custom element is invalid while a flag of its setValidity is set; its message may be empty.
        if (IsFormAssociatedCustomElement(control))
        {
            return control.Internals!.Validity == ValidityFlags.None ? null : control.Internals.ValidationMessage;
        }

        var required = control.HasAttribute("required");
        if (IsCheckbox(control))
        {
            return required && !FormControlState.IsChecked(control) ? "Please tick this box if you want to proceed." : null;
        }

        if (IsRadio(control))
        {
            return required && !RadioGroup(control).Any(FormControlState.IsChecked) ? "Please select one of these options." : null;
        }

        if (IsSelect(control))
        {
            if (!required)
            {
                return null;
            }

            var options = Options(control);
            var selected = options.Where(FormControlState.IsSelected).ToList();
            if (selected.Count == 0 && IsDropDown(control) && options.FirstOrDefault(o => !IsDisabled(o)) is { } first)
            {
                // A drop-down shows its first enabled option as selected until Core's selectedness setting runs.
                selected.Add(first);
            }

            // The placeholder label option: the first option of a required drop-down, with an empty value, directly in the select.
            var placeholder = IsDropDown(control) && options.Count > 0 && options[0].ParentElement == control && OptionValue(options[0]).Length == 0
                ? options[0]
                : null;
            return selected.Count == 0 || selected.All(o => o == placeholder) ? "Please select an item in the list." : null;
        }

        if (control.LocalName == "input" && InputType(control) == "file")
        {
            return required && (control.FormState?.Files.Count ?? 0) == 0 ? "Please select a file." : null;
        }

        if (!IsTextControl(control))
        {
            return null;
        }

        var value = ValueOf(control);
        if (value.Length == 0)
        {
            return required ? "Please fill in this field." : null;
        }

        if (LengthMessage(control, value) is { } lengthMessage)
        {
            return lengthMessage;
        }

        if (control.LocalName == "textarea")
        {
            return null;
        }

        switch (InputType(control))
        {
            case "email":
                var addresses = control.HasAttribute("multiple") ? value.Split(',').Select(a => a.Trim()) : [value];
                if (!addresses.All(IsValidEmail))
                {
                    return "Please enter an email address.";
                }

                break;
            case "url":
                // The own URL parser without a base: a path like "/foo" is no absolute URL (Uri would take it as a file path).
                if (!Url.TryParse(value, null, out _))
                {
                    return "Please enter a URL.";
                }

                break;
            case "number" or "range":
                if (NumberMessage(control, value) is { } numberMessage)
                {
                    return numberMessage;
                }

                break;
        }

        if (control.GetAttribute("pattern") is { Length: > 0 } pattern && !MatchesPattern(pattern, value))
        {
            return control.GetAttribute("title") is { Length: > 0 } title
                ? "Please match the requested format: " + title
                : "Please match the requested format.";
        }

        return null;
    }

    // HTML 4.10.5.1.5: a valid email address (the standard's own expression).
    private static readonly Regex Email = new(
        @"^[a-zA-Z0-9.!#$%&'*+/=?^_`{|}~-]+@[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?(?:\.[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)*$",
        RegexOptions.CultureInvariant);

    private static bool IsValidEmail(string address) => Email.IsMatch(address);

    // The pattern must match the whole value (HTML: ^(?:pattern)$, here with .NET's regex syntax and a time limit).
    private static bool MatchesPattern(string pattern, string value)
    {
        try
        {
            return Regex.IsMatch(value, "^(?:" + pattern + ")$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }
        catch (ArgumentException)
        {
            // An invalid pattern is ignored.
            return true;
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    private static string? NumberMessage(Element control, string value)
    {
        if (!TryNumber(value, out var number))
        {
            return "Please enter a number.";
        }

        var hasMin = TryNumber(control.GetAttribute("min"), out var min);
        if (hasMin && number < min)
        {
            return "Value must be greater than or equal to " + Format(min) + ".";
        }

        if (TryNumber(control.GetAttribute("max"), out var max) && number > max)
        {
            return "Value must be less than or equal to " + Format(max) + ".";
        }

        var stepText = control.GetAttribute("step")?.Trim();
        if (string.Equals(stepText, "any", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var step = TryNumber(stepText, out var parsed) && parsed > 0 ? parsed : 1;
        var stepBase = hasMin ? min : TryNumber(control.GetAttribute("value"), out var initial) ? initial : 0;
        var steps = (number - stepBase) / step;
        if (Math.Abs(steps - Math.Round(steps)) > 1e-9)
        {
            var lower = stepBase + Math.Floor(steps) * step;
            return "Please enter a valid value. The two nearest valid values are " + Format(lower) + " and " + Format(lower + step) + ".";
        }

        return null;
    }

    /// <summary>A valid floating-point number (HTML 2.3.4.3), finite.</summary>
    public static bool TryNumber(string? text, out double number) =>
        double.TryParse(text?.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out number) && double.IsFinite(number);

    private static string Format(double number) => number.ToString("0.##########", CultureInfo.InvariantCulture);

    // HTML 4.10.18.3: minlength and maxlength only constrain a value the user edited (the dirty value flag).
    private static string? LengthMessage(Element control, string value)
    {
        if (control.FormState is not { Dirty: true })
        {
            return null;
        }

        var length = value.EnumerateRunes().Count();
        if (Length(control, "minlength") is { } min && length < min)
        {
            return "Please lengthen this text to " + min + " characters or more.";
        }

        return Length(control, "maxlength") is { } max && length > max
            ? "Please shorten this text to " + max + " characters or less."
            : null;
    }

    private static int? Length(Element control, string name) =>
        int.TryParse(control.GetAttribute(name)?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
}
