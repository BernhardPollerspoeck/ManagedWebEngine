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

    public static string InputType(Element element) => FormValidation.InputType(element);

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
    public static bool IsDropDown(Element select) => FormValidation.IsDropDown(select);

    /// <summary>Disabled (HTML 4.10.18.5), see <see cref="FormValidation.IsDisabled"/>.</summary>
    public static bool IsDisabled(Element element) => FormValidation.IsDisabled(element);

    /// <summary>The form owner (HTML 4.10.17.3), see <see cref="FormValidation.FormOwner"/>.</summary>
    public static Element? FormOwner(Element control) => FormValidation.FormOwner(control);

    public static Element? FindById(Document document, string id) => FormValidation.FindById(document, id);

    public static IEnumerable<Element> Descendants(Node root) => FormValidation.Descendants(root);

    /// <summary>
    /// The listed elements (input, select, textarea, button and form-associated custom elements, #1307) whose form owner is
    /// <paramref name="form"/>, in tree order.
    /// </summary>
    public static List<Element> Controls(Element form) =>
        [.. Descendants(form.NodeDocument).Where(e => (e.IsHtml && ListedNames.Contains(e.LocalName)
            || FormValidation.IsFormAssociatedCustomElement(e)) && FormOwner(e) == form)];

    /// <summary>The control a label labels (HTML 4.10.4), see <see cref="FormValidation.LabeledControl"/>.</summary>
    public static Element? LabeledControl(Element label) => FormValidation.LabeledControl(label);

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

            // :indeterminate, :valid and :invalid of a radio button follow its whole group (#1234).
            other.NoteFormStateChanged();
        }
    }

    /// <summary>The radio button group (HTML 4.10.5.1.18), see <see cref="FormValidation.RadioGroup"/>.</summary>
    public static List<Element> RadioGroup(Element radio) => FormValidation.RadioGroup(radio);

    /// <summary>The options of a select in tree order (its option children and those of its optgroup children).</summary>
    public static List<Element> Options(Element select) => FormValidation.Options(select);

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
    public static string OptionValue(Element option) => FormValidation.OptionValue(option);

    /// <summary>The label of an option (HTML 4.10.10): the label attribute if it is not empty, else its text, white space collapsed.</summary>
    public static string OptionLabel(Element option) => option.GetAttribute("label") is { Length: > 0 } label
        ? label
        : string.Join(' ', (option.TextContent ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The reset algorithm of every control of the form (HTML 4.10.21.4): back to the attributes and the text.</summary>
    public static void Reset(Element form)
    {
        foreach (var control in Controls(form))
        {
            if (FormValidation.IsFormAssociatedCustomElement(control))
            {
                // A form-associated custom element resets itself in its formResetCallback (#1307).
                control.NodeDocument.CustomElementReactions?.FormReset(control);
            }
            else if (TextFields.IsTextControl(control))
            {
                TextFields.StateOf(control).Reset(TextFields.IsMultiline(control)
                    ? (control.TextContent ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n')
                    : (control.GetAttribute("value") ?? string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty));
            }
            else if (IsCheckbox(control) || IsRadio(control))
            {
                StateOf(control).Checked = control.HasAttribute("checked");
            }
            else if (control.LocalName == "input" && InputType(control) == "file" && control.FormState is { } fileState)
            {
                fileState.Files = [];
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
    public static List<(string Name, string Value)> EntryList(Element form, Element? submitter) =>
        [.. FileEntryList(form, submitter).Select(e => (e.Name, e.Value))];

    /// <summary>
    /// <see cref="EntryList"/> with the files of file inputs (#1273): an entry per chosen file whose value is the file's name,
    /// or one without a file and an empty name when none is chosen.
    /// </summary>
    /// <param name="forScript">
    /// The list for a page script (<c>new FormData(form)</c>): a password the host filled reads empty until the
    /// person interacts with the page (#1392), as its <c>value</c> does.
    /// </param>
    public static List<(string Name, string Value, SelectedFile? File)> FileEntryList(Element form, Element? submitter, bool forScript = false)
    {
        var entries = new List<(string, string, SelectedFile?)>();
        foreach (var control in Controls(form))
        {
            // A form-associated custom element (#1307): the entries of its FormData value, or its string or file under its
            // name; a disabled one adds none.
            if (FormValidation.IsFormAssociatedCustomElement(control))
            {
                if (!IsDisabled(control))
                {
                    entries.AddRange(control.Internals!.Entries().Select(e => (e.Name, e.Value, e.File)));
                }

                continue;
            }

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
                    entries.Add((name, control.GetAttribute("value") ?? string.Empty, null));
                }

                continue;
            }

            if (IsCheckbox(control) || IsRadio(control))
            {
                if (FormControlState.IsChecked(control))
                {
                    entries.Add((name, control.GetAttribute("value") ?? "on", null));
                }

                continue;
            }

            if (IsSelect(control))
            {
                SelectStateOf(control);
                foreach (var option in Options(control).Where(o => o.FormState!.Selected && !IsDisabled(o)))
                {
                    entries.Add((name, OptionValue(option), null));
                }

                continue;
            }

            if (control.LocalName == "input" && InputType(control) == "file")
            {
                // HTML 4.10.21.4: an empty file entry when no file is chosen, else one per file.
                var files = control.FormState?.Files ?? [];
                if (files.Count == 0)
                {
                    entries.Add((name, string.Empty, new SelectedFile(string.Empty, "application/octet-stream", 0, [])));
                }

                foreach (var file in files)
                {
                    entries.Add((name, file.Name, file));
                }

                continue;
            }

            if (control.LocalName == "input" && InputType(control) == "hidden")
            {
                var hidden = control.GetAttribute("value") ?? string.Empty;
                entries.Add((name, name.Equals("_charset_", StringComparison.OrdinalIgnoreCase) && hidden.Length == 0 ? "UTF-8" : hidden, null));
                continue;
            }

            entries.Add((name, forScript && control.FormState is { ValueHiddenFromScript: true } ? string.Empty : ValueOf(control), null));
        }

        return [.. entries.Select(e => (NormalizeLineBreaks(e.Item1), e.Item3 is null ? NormalizeLineBreaks(e.Item2) : e.Item2, e.Item3))];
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
        var fileEntries = FileEntryList(form, submitter);
        var entries = fileEntries.Select(e => (e.Name, e.Value)).ToList();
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
            "multipart/form-data" => Multipart(fileEntries, action!.Href, target),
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

    private static FormSubmission Multipart(List<(string Name, string Value, SelectedFile? File)> entries, string action, string? target)
    {
        var boundary = "----ManagedWebEngineFormBoundary" + Guid.NewGuid().ToString("N");
        using var body = new MemoryStream();
        void Write(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            body.Write(bytes, 0, bytes.Length);
        }

        foreach (var (name, value, file) in entries)
        {
            Write("--" + boundary + "\r\nContent-Disposition: form-data; name=\"" + EscapeMultipartName(name) + "\"");
            if (file is null)
            {
                Write("\r\n\r\n" + value + "\r\n");
                continue;
            }

            // A file part (HTML 4.10.21.7): its name as filename, its type (application/octet-stream when unknown), its bytes.
            Write("; filename=\"" + EscapeMultipartName(file.Name) + "\"\r\nContent-Type: "
                + (file.Type.Length > 0 ? file.Type : "application/octet-stream") + "\r\n\r\n");
            body.Write(file.Bytes, 0, file.Bytes.Length);
            Write("\r\n");
        }

        Write("--" + boundary + "--\r\n");
        return new FormSubmission(action, "POST", body.ToArray(), "multipart/form-data; boundary=" + boundary, target);
    }

    // HTML 4.10.21.7: LF as %0A, CR as %0D, " as %22 in the name of a multipart part.
    private static string EscapeMultipartName(string name) => name.Replace("\n", "%0A").Replace("\r", "%0D").Replace("\"", "%22");

    /// <summary>
    /// Statically validates the constraints of the form's controls (HTML 4.10.20.2): every invalid control in tree order with its
    /// message; empty if every control is valid.
    /// </summary>
    public static List<(Element Control, string Message)> InvalidControls(Element form)
    {
        var invalid = new List<(Element, string)>();
        foreach (var control in Controls(form))
        {
            if (ValidationMessage(control) is { } message)
            {
                invalid.Add((control, message));
            }
        }

        return invalid;
    }

    /// <summary>The message of the control's validity (its custom validity message first), null if it is valid or barred from validation.</summary>
    public static string? ValidationMessage(Element control)
    {
        if (IsSelect(control))
        {
            // Run the selectedness setting algorithm first, so the check sees the options the select shows.
            SelectStateOf(control);
        }

        return FormValidation.ValidationMessage(control);
    }
}
