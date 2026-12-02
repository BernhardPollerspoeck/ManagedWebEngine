using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>A form submission ready to go (HTML 4.10.21.3): the URL, "GET" or "POST", and for POST the body and its content type.</summary>
internal sealed record FormSubmission(string Url, string Method, byte[]? Body, string? ContentType, string? Target);

/// <summary>
/// The form logic of #1180 on the DOM and its form control state: form owner, checkedness and radio groups, selectedness of
/// select, reset, constraint validation (required, type email/url, pattern, min/max/step) and form submission (the entry list
/// of the successful controls, encoded as application/x-www-form-urlencoded, multipart/form-data or text/plain). Always UTF-8.
/// Engine thread only.
/// </summary>
internal static class Forms
{
    private static readonly HashSet<string> ListedNames = new(StringComparer.Ordinal) { "input", "select", "textarea", "button" };

    // HTML 4.10.21.2: the input types that block implicit submission when a form has more than one of them.
    private static readonly HashSet<string> BlocksImplicitSubmission = new(StringComparer.Ordinal)
    {
        "text", "search", "url", "tel", "email", "password", "date", "month", "week", "time", "datetime-local", "number",
    };

    public static string InputType(Element element) => (element.GetAttribute("type") ?? "text").Trim().ToLowerInvariant();

    private static bool IsInput(Element element, string type) => element.LocalName == "input" && InputType(element) == type;

    public static bool IsCheckbox(Element element) => element.IsHtml && IsInput(element, "checkbox");

    public static bool IsRadio(Element element) => element.IsHtml && IsInput(element, "radio");

    /// <summary>A submit button: button without type or with type=submit (or an unknown type), input type=submit.</summary>
    public static bool IsSubmitButton(Element element) => element.IsHtml && (element.LocalName == "button"
        ? (element.GetAttribute("type")?.Trim().ToLowerInvariant() ?? "submit") is not ("reset" or "button")
        : IsInput(element, "submit"));

    public static bool IsResetButton(Element element) => element.IsHtml && (element.LocalName == "button"
        ? element.GetAttribute("type")?.Trim().ToLowerInvariant() == "reset"
        : IsInput(element, "reset"));

    public static bool IsSelect(Element element) => element.IsHtml && element.LocalName == "select";

    /// <summary>A select drawn as a drop-down (no multiple, size 1 or none); otherwise a list box.</summary>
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

    /// <summary>The form owner (HTML 4.10.17.3): the form the form attribute names by id, else the nearest form ancestor.</summary>
    public static Element? FormOwner(Element control)
    {
        if (control.GetAttribute("form") is { } id)
        {
            return id.Length > 0 && FindById(control.NodeDocument, id) is { LocalName: "form" } named ? named : null;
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

    /// <summary>The listed elements (input, select, textarea, button) whose form owner is <paramref name="form"/>, in tree order.</summary>
    public static List<Element> Controls(Element form) =>
        [.. Descendants(form.NodeDocument).Where(e => e.IsHtml && ListedNames.Contains(e.LocalName) && FormOwner(e) == form)];

    /// <summary>The control a label labels (HTML 4.10.4): the element its for attribute names, else its first labelable descendant.</summary>
    public static Element? LabeledControl(Element label)
    {
        if (label.GetAttribute("for") is { } id)
        {
            return FindById(label.NodeDocument, id) is { } target && IsLabelable(target) ? target : null;
        }

        return Descendants(label).FirstOrDefault(IsLabelable);
    }

    private static bool IsLabelable(Element element) => element.IsHtml
        && (element.LocalName is "select" or "textarea" or "button" || element.LocalName == "input" && InputType(element) != "hidden");

    /// <summary>The checkbox's or radio button's state, created on first use (checkedness from the checked attribute).</summary>
    public static FormControlState StateOf(Element control) =>
        control.GetOrCreateFormState(control.GetAttribute("value") ?? string.Empty);

    /// <summary>A click on a checkbox toggles it; on a radio button checks it and unchecks the others of its group.</summary>
    public static void Activate(Element control)
    {
        if (IsCheckbox(control))
        {
            var state = StateOf(control);
            state.Checked = !state.Checked;
        }
        else if (IsRadio(control))
        {
            Check(control);
        }
    }

    /// <summary>Checks a radio button; the other radio buttons of its group (same name, same form owner) are unchecked.</summary>
    public static void Check(Element radio)
    {
        StateOf(radio).Checked = true;
        foreach (var other in RadioGroup(radio))
        {
            if (other != radio)
            {
                StateOf(other).Checked = false;
            }
        }
    }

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

    /// <summary>
    /// The select's state and the states of its options, created on first use from the selected attributes, then the
    /// selectedness setting algorithm (HTML 4.10.7): a drop-down keeps only the last selected option, or selects the first
    /// enabled one when none is.
    /// </summary>
    public static FormControlState SelectStateOf(Element select)
    {
        var fresh = select.FormState is null;
        var state = select.GetOrCreateFormState(string.Empty);
        var options = Options(select);
        foreach (var option in options)
        {
            fresh |= option.FormState is null;
            option.GetOrCreateFormState(string.Empty);
        }

        if (fresh)
        {
            FixSelectedness(select, options);
        }

        return state;
    }

    private static void FixSelectedness(Element select, List<Element> options)
    {
        if (!IsDropDown(select))
        {
            return;
        }

        var selected = options.Where(o => o.FormState!.Selected).ToList();
        if (selected.Count == 0)
        {
            if (options.FirstOrDefault(o => !IsDisabled(o)) is { } first)
            {
                first.FormState!.Selected = true;
            }
        }
        else
        {
            foreach (var option in selected.SkipLast(1))
            {
                option.FormState!.Selected = false;
            }
        }
    }

    /// <summary>Selects <paramref name="option"/> of the select; without <paramref name="add"/> every other option is deselected.</summary>
    public static void SelectOption(Element select, Element option, bool add = false)
    {
        SelectStateOf(select);
        foreach (var each in Options(select))
        {
            if (each == option)
            {
                each.FormState!.Selected = !add || !each.FormState.Selected || IsDropDown(select);
            }
            else if (!add)
            {
                each.FormState!.Selected = false;
            }
        }
    }

    /// <summary>The index of the (last) selected option, -1 if none.</summary>
    public static int SelectedIndex(Element select)
    {
        SelectStateOf(select);
        return Options(select).FindLastIndex(o => o.FormState!.Selected);
    }

    /// <summary>The next enabled option from <paramref name="index"/> in <paramref name="step"/> direction; the index itself if none.</summary>
    public static int NextEnabled(List<Element> options, int index, int step)
    {
        for (var i = index + step; i >= 0 && i < options.Count; i += step)
        {
            if (!IsDisabled(options[i]))
            {
                return i;
            }
        }

        return index;
    }

    /// <summary>The option's value: its value attribute, else its text with white space stripped and collapsed.</summary>
    public static string OptionValue(Element option) => option.GetAttribute("value") ?? CollapseWhiteSpace(option.TextContent ?? string.Empty);

    private static string CollapseWhiteSpace(string text) =>
        string.Join(' ', text.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The reset algorithm of every control of the form (HTML 4.10.21.4): back to the attributes and the text.</summary>
    public static void Reset(Element form)
    {
        foreach (var control in Controls(form))
        {
            if (TextFields.IsTextControl(control))
            {
                TextFields.StateOf(control).Reset(TextFields.IsMultiline(control)
                    ? (control.TextContent ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n')
                    : (control.GetAttribute("value") ?? string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty));
            }
            else if (IsCheckbox(control) || IsRadio(control))
            {
                StateOf(control).Checked = control.HasAttribute("checked");
            }
            else if (IsSelect(control))
            {
                SelectStateOf(control);
                var options = Options(control);
                foreach (var option in options)
                {
                    option.FormState!.Selected = option.HasAttribute("selected");
                }

                FixSelectedness(control, options);
            }
        }
    }

    /// <summary>
    /// The default button of a form (HTML 4.10.21.2): its first submit button in tree order; the form for implicit submission
    /// when it has none and at most one field that blocks implicit submission.
    /// </summary>
    public static Element? DefaultButton(Element form) => Controls(form).FirstOrDefault(IsSubmitButton);

    public static bool AllowsImplicitSubmission(Element form) =>
        Controls(form).Count(c => c.LocalName == "input" && BlocksImplicitSubmission.Contains(InputType(c))) <= 1;

    /// <summary>
    /// The entry list of the form (HTML 4.10.21.4, constructing the entry list): every control with a name that is not disabled,
    /// not a button other than the submitter, a checkbox or radio button only when checked, every selected option of a select;
    /// hidden _charset_ carries "UTF-8". Line breaks of names and values are normalised to CRLF.
    /// </summary>
    public static List<(string Name, string Value)> EntryList(Element form, Element? submitter)
    {
        var entries = new List<(string, string)>();
        foreach (var control in Controls(form))
        {
            var name = control.GetAttribute("name");
            if (string.IsNullOrEmpty(name) || IsDisabled(control))
            {
                continue;
            }

            var isButton = control.LocalName == "button" || control.LocalName == "input" && InputType(control) is "submit" or "reset" or "button" or "image";
            if (isButton)
            {
                if (control == submitter)
                {
                    entries.Add((name, control.GetAttribute("value") ?? string.Empty));
                }

                continue;
            }

            if (IsCheckbox(control) || IsRadio(control))
            {
                if (FormControlState.IsChecked(control))
                {
                    entries.Add((name, control.GetAttribute("value") ?? "on"));
                }

                continue;
            }

            if (IsSelect(control))
            {
                SelectStateOf(control);
                foreach (var option in Options(control).Where(o => o.FormState!.Selected && !IsDisabled(o)))
                {
                    entries.Add((name, OptionValue(option)));
                }

                continue;
            }

            if (control.LocalName == "input" && InputType(control) == "file")
            {
                // File upload is out of scope (#1180).
                continue;
            }

            if (control.LocalName == "input" && InputType(control) == "hidden")
            {
                var hidden = control.GetAttribute("value") ?? string.Empty;
                entries.Add((name, name.Equals("_charset_", StringComparison.OrdinalIgnoreCase) && hidden.Length == 0 ? "UTF-8" : hidden));
                continue;
            }

            entries.Add((name, ValueOf(control)));
        }

        return [.. entries.Select(e => (NormalizeLineBreaks(e.Item1), NormalizeLineBreaks(e.Item2)))];
    }

    /// <summary>The current value of a text control (its state's value, else its initial value).</summary>
    public static string ValueOf(Element control) => control.FormState?.Value ?? TextFields.StateOf(control).Value;

    private static string NormalizeLineBreaks(string value) =>
        value.Contains('\r') || value.Contains('\n') ? value.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n") : value;

    /// <summary>
    /// Plans the submission of <paramref name="form"/> by <paramref name="submitter"/> (null: implicit submission or a script):
    /// action, method, enctype and target of the submitter's formaction/formmethod/formenctype/formtarget, else the form's;
    /// GET puts the urlencoded data into the action's query, POST into the body. Null if the action is no valid URL.
    /// </summary>
    public static FormSubmission? Plan(Element form, Element? submitter, Url documentUrl, Url baseUrl)
    {
        string? Attribute(string formAttribute, string submitterAttribute) =>
            submitter is not null && submitter.HasAttribute(submitterAttribute) ? submitter.GetAttribute(submitterAttribute)
                : form.GetAttribute(formAttribute);

        var actionText = Attribute("action", "formaction")?.Trim();
        Url? action;
        if (string.IsNullOrEmpty(actionText))
        {
            action = documentUrl;
        }
        else if (!Url.TryParse(actionText, baseUrl, out action))
        {
            return null;
        }

        var method = Attribute("method", "formmethod")?.Trim().ToLowerInvariant() == "post" ? "POST" : "GET";
        var enctype = Attribute("enctype", "formenctype")?.Trim().ToLowerInvariant() switch
        {
            "multipart/form-data" => "multipart/form-data",
            "text/plain" => "text/plain",
            _ => "application/x-www-form-urlencoded",
        };
        var target = Attribute("target", "formtarget")?.Trim();
        var entries = EntryList(form, submitter);
        if (method == "GET")
        {
            var href = action!.Href;
            var hash = href.IndexOf('#');
            var fragment = hash >= 0 ? href[hash..] : string.Empty;
            var withoutFragment = hash >= 0 ? href[..hash] : href;
            var query = withoutFragment.IndexOf('?');
            var path = query >= 0 ? withoutFragment[..query] : withoutFragment;
            return new FormSubmission(path + "?" + UrlEncoded(entries) + fragment, "GET", null, null, target);
        }

        return enctype switch
        {
            "multipart/form-data" => Multipart(entries, action!.Href, target),
            "text/plain" => new FormSubmission(action!.Href, "POST", Encoding.UTF8.GetBytes(TextPlain(entries)), "text/plain;charset=UTF-8", target),
            _ => new FormSubmission(action!.Href, "POST", Encoding.ASCII.GetBytes(UrlEncoded(entries)), "application/x-www-form-urlencoded", target),
        };
    }

    /// <summary>The application/x-www-form-urlencoded serializer (URL standard 5.2) over UTF-8.</summary>
    public static string UrlEncoded(IEnumerable<(string Name, string Value)> entries) =>
        string.Join('&', entries.Select(e => Percent(e.Name) + "=" + Percent(e.Value)));

    private static string Percent(string text)
    {
        var builder = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            if (b == ' ')
            {
                builder.Append('+');
            }
            else if (b is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9'
                or (byte)'*' or (byte)'-' or (byte)'.' or (byte)'_')
            {
                builder.Append((char)b);
            }
            else
            {
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    /// <summary>The text/plain encoding (HTML 4.10.21.8): one "name=value" line per entry, each ended by CRLF.</summary>
    public static string TextPlain(IEnumerable<(string Name, string Value)> entries) =>
        string.Concat(entries.Select(e => e.Name + "=" + e.Value + "\r\n"));

    private static FormSubmission Multipart(List<(string Name, string Value)> entries, string action, string? target)
    {
        var boundary = "----ManagedWebEngineFormBoundary" + Guid.NewGuid().ToString("N");
        var builder = new StringBuilder();
        foreach (var (name, value) in entries)
        {
            builder.Append("--").Append(boundary).Append("\r\n")
                .Append("Content-Disposition: form-data; name=\"").Append(EscapeMultipartName(name)).Append("\"\r\n\r\n")
                .Append(value).Append("\r\n");
        }

        builder.Append("--").Append(boundary).Append("--\r\n");
        return new FormSubmission(action, "POST", Encoding.UTF8.GetBytes(builder.ToString()), "multipart/form-data; boundary=" + boundary, target);
    }

    // HTML 4.10.21.7: LF as %0A, CR as %0D, " as %22 in the name of a multipart part.
    private static string EscapeMultipartName(string name) => name.Replace("\n", "%0A").Replace("\r", "%0D").Replace("\"", "%22");

    /// <summary>
    /// Statically validates the constraints of the form's controls (HTML 4.10.20.2, the subset of #1180): the first invalid
    /// control in tree order and its message, or null if every control is valid.
    /// </summary>
    public static (Element Control, string Message)? FirstInvalid(Element form)
    {
        foreach (var control in Controls(form))
        {
            if (ValidationMessage(control) is { } message)
            {
                return (control, message);
            }
        }

        return null;
    }

    /// <summary>The message of the first constraint the control breaks, null if it is valid or barred from validation.</summary>
    public static string? ValidationMessage(Element control)
    {
        if (IsDisabled(control) || control.HasAttribute("readonly") && control.LocalName != "select")
        {
            return null;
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

            SelectStateOf(control);
            var options = Options(control);
            var selected = options.Where(o => o.FormState!.Selected).ToList();
            // The placeholder label option: the first option of a required drop-down, with an empty value, directly in the select.
            var placeholder = IsDropDown(control) && options.Count > 0 && options[0].ParentElement == control && OptionValue(options[0]).Length == 0
                ? options[0]
                : null;
            return selected.Count == 0 || selected.All(o => o == placeholder) ? "Please select an item in the list." : null;
        }

        if (!TextFields.IsTextControl(control))
        {
            return null;
        }

        var value = ValueOf(control);
        if (value.Length == 0)
        {
            return required ? "Please fill in this field." : null;
        }

        if (TextFields.IsMultiline(control))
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

    private static bool TryNumber(string? text, out double number) =>
        double.TryParse(text?.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out number) && double.IsFinite(number);

    private static string Format(double number) => number.ToString("0.##########", CultureInfo.InvariantCulture);
}
