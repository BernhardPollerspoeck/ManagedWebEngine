using System.Diagnostics;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// The password manager hooks (#1392): the page finds its login forms (<see cref="LoginFormsFound"/>), says when one of their
/// fields gets the focus (<see cref="LoginFieldFocused"/>) and when the person submits a login (<see cref="LoginSubmitted"/>),
/// and fills a login on the host's word (<see cref="FillLogin"/>). The store, its encryption and its UI are the host's.
/// Passwords go only into these messages: never into the console, a log or an exception.
/// </summary>
internal sealed partial class Page
{
    // How long a login form scan waits after the last one, so a page that inserts fields one by one is scanned once.
    private static readonly TimeSpan LoginScanInterval = TimeSpan.FromMilliseconds(100);

    // How long after a request the page started a removed or hidden password field, or a pushState, counts as a login.
    private static readonly TimeSpan LoginRequestWindow = TimeSpan.FromSeconds(5);

    /// <summary>A login form found by the last scan: the frame it is in, its form (or container) and its fields.</summary>
    private sealed record LoginGroup(BrowsingContext Context, Element Container, bool IsForm, Element? Username,
        List<(Element Field, LoginFieldKind Kind)> Passwords);

    /// <summary>A value the person typed or the host filled into a field of a login form, and whether it was reported.</summary>
    private sealed class EnteredValue(string value, LoginGroup? group)
    {
        public string Value { get; } = value;

        /// <summary>The login form the field was in when the value was entered (a page may remove the form afterwards).</summary>
        public LoginGroup? Group { get; } = group;

        public bool Reported { get; set; }
    }

    private readonly Dictionary<string, LoginGroup> _loginGroups = new(StringComparer.Ordinal);
    private readonly Dictionary<BrowsingContext, string> _publishedLoginForms = [];
    private readonly Dictionary<Element, EnteredValue> _enteredLoginValues = [];
    private readonly List<Element> _hiddenFilledPasswords = [];
    private long _lastLoginScan;
    private bool _loginScanDue = true;
    private bool _loginScanPending;
    private long _lastScriptRequest;
    private Element? _reportedFocus;

    /// <summary>A script of the page started a request (fetch, XMLHttpRequest).</summary>
    internal void NoteScriptRequest() => _lastScriptRequest = Stopwatch.GetTimestamp();

    /// <summary>
    /// After a frame's layout: scans the login forms when the DOM changed (at most every <see cref="LoginScanInterval"/>),
    /// reports a newly focused login field, and a password field the person typed into that went away or was hidden within
    /// <see cref="LoginRequestWindow"/> after a request (a login without form submission).
    /// </summary>
    private void UpdateLogins(bool layoutChanged)
    {
        _loginScanDue |= layoutChanged;
        if (_loginScanDue)
        {
            var now = Stopwatch.GetTimestamp();
            if (Stopwatch.GetElapsedTime(_lastLoginScan, now) >= LoginScanInterval)
            {
                _loginScanDue = false;
                _lastLoginScan = now;
                ScanLoginForms();
            }
            else if (!_loginScanPending)
            {
                _loginScanPending = true;
                var document = _top.Document;
                _ = ScanLaterAsync();

                async Task ScanLaterAsync()
                {
                    await Task.Delay(LoginScanInterval);
                    _loginScanPending = false;
                    if (_top.Document == document && document is not null)
                    {
                        _needsFrame = true;
                    }
                }
            }
        }

        ReportFocusedLoginField();
        ReportFocusedWebAuthnField();
        ReportVanishedPasswords();
    }

    private void ScanLoginForms()
    {
        _loginGroups.Clear();
        var contexts = _top.Descendants().ToList();
        foreach (var context in contexts)
        {
            if (context.Document is not { } document)
            {
                continue;
            }

            var forms = new List<LoginForm>();
            foreach (var group in FindLoginGroups(context, document))
            {
                var id = group.Container.NodeId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                _loginGroups[id] = group;
                forms.Add(new LoginForm(id, ActionOrigin(group), group.Username is { } user ? LoginFieldOf(context, user, LoginFieldKind.Username) : null,
                    [.. group.Passwords.Select(p => LoginFieldOf(context, p.Field, p.Kind))]));
            }

            // A frame is reported when its list changed (not when only the boxes moved); an empty list once, after it had one.
            var key = document.NodeId + "|" + string.Join(";", forms.Select(f =>
                f.FormId + ":" + f.Username?.FieldId + ":" + string.Join(",", f.Passwords.Select(p => p.FieldId + p.Kind))));
            var had = _publishedLoginForms.TryGetValue(context, out var last);
            if (had ? last == key : forms.Count == 0)
            {
                continue;
            }

            _publishedLoginForms[context] = key;
            Publish(new LoginFormsFound(_id, FrameIdOf(context), document.Origin.Serialize(), IsSecure(context, document), [.. forms]));
        }

        foreach (var gone in _publishedLoginForms.Keys.Where(c => !contexts.Contains(c)).ToList())
        {
            _publishedLoginForms.Remove(gone);
        }
    }

    /// <summary>The login forms of a document: forms with a password field, and groups of such fields without a form.</summary>
    private static List<LoginGroup> FindLoginGroups(BrowsingContext context, Document document)
    {
        var groups = new List<LoginGroup>();
        var seen = new HashSet<Element>();
        foreach (var password in Forms.Descendants(document).Where(IsPasswordField).ToList())
        {
            if (seen.Contains(password))
            {
                continue;
            }

            var form = Forms.FormOwner(password);
            var container = form ?? LoginContainer(password);
            var controls = form is not null ? Forms.Controls(form)
                : Forms.Descendants(container).Where(c => c.LocalName == "input" && Forms.FormOwner(c) is null).ToList();
            var passwords = controls.Where(IsPasswordField).ToList();
            seen.UnionWith(passwords);
            groups.Add(new LoginGroup(context, container, form is not null, UsernameField(controls, passwords[0]), KindsOf(passwords)));
        }

        return groups;
    }

    private static bool IsPasswordField(Element element) => element.IsHtml && TextFields.IsPassword(element);

    private static bool IsUsernameCandidate(Element element) =>
        element.IsHtml && element.LocalName == "input" && Forms.InputType(element) is "text" or "email" or "tel";

    private static string[] AutocompleteTokens(Element element) =>
        (element.GetAttribute("autocomplete") ?? string.Empty).ToLowerInvariant()
            .Split((char[])[' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The container of password fields without a form: the nearest ancestor that also holds a text, email or tel input, else
    /// the field's parent.
    /// </summary>
    private static Element LoginContainer(Element password)
    {
        for (var ancestor = password.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            if (ancestor.LocalName == "body")
            {
                return ancestor;
            }

            if (Forms.Descendants(ancestor).Any(c => IsUsernameCandidate(c) && Forms.FormOwner(c) is null))
            {
                return ancestor;
            }
        }

        return password.ParentElement ?? password;
    }

    /// <summary>
    /// The username field: one marked <c>autocomplete=username</c> (or with an email or webauthn token), else the nearest text,
    /// email or tel input before the first password field.
    /// </summary>
    private static Element? UsernameField(List<Element> controls, Element firstPassword)
    {
        var marked = controls.FirstOrDefault(c => c.IsHtml && c.LocalName == "input" && !IsPasswordField(c)
            && AutocompleteTokens(c).Any(t => t is "username" or "email" or "webauthn"));
        if (marked is not null)
        {
            return marked;
        }

        Element? before = null;
        foreach (var control in controls)
        {
            if (control == firstPassword)
            {
                break;
            }

            if (IsUsernameCandidate(control))
            {
                before = control;
            }
        }

        return before;
    }

    /// <summary>
    /// The kinds of a form's password fields: by <c>autocomplete</c> (current-password, new-password); unmarked ones: alone the
    /// current password; with two, both new (sign-up: password and its confirmation); with three, the current and two new.
    /// </summary>
    private static List<(Element Field, LoginFieldKind Kind)> KindsOf(List<Element> passwords)
    {
        var result = new List<(Element, LoginFieldKind)>();
        for (var i = 0; i < passwords.Count; i++)
        {
            var tokens = AutocompleteTokens(passwords[i]);
            var kind = tokens.Contains("current-password") ? LoginFieldKind.CurrentPassword
                : tokens.Contains("new-password") ? LoginFieldKind.NewPassword
                : passwords.Count == 1 ? LoginFieldKind.CurrentPassword
                : passwords.Count == 2 ? LoginFieldKind.NewPassword
                : i == 0 ? LoginFieldKind.CurrentPassword
                : LoginFieldKind.NewPassword;
            result.Add((passwords[i], kind));
        }

        return result;
    }

    private static string ActionOrigin(LoginGroup group)
    {
        var document = group.Context.Document!;
        if (group.IsForm && group.Context.BaseUrl is { } baseUrl
            && Primitives.Url.TryParse((group.Container.GetAttribute("action") ?? string.Empty).Trim() is { Length: > 0 } action ? action : document.Url.Href,
                baseUrl, out var url))
        {
            return Origin(url!).Serialize();
        }

        return document.Origin.Serialize();
    }

    private static Primitives.Origin Origin(Primitives.Url url) =>
        url.Scheme is "http" or "https" or "ws" or "wss" or "ftp"
            ? Primitives.Origin.Tuple(url.Scheme, url.Host, url.Port)
            : Primitives.Origin.CreateOpaque();

    private static bool IsSecure(BrowsingContext context, Document document) =>
        ScriptRunner.SecureContextOf(document.Url, context, context.Parent is not { Document: { } parent } || IsSecure(context.Parent, parent));

    /// <summary>The frame's name in the login messages: "0" for the page's own document, else its iframe element's node.</summary>
    private static string FrameIdOf(BrowsingContext context) =>
        context.IsTop || context.Container is null ? "0" : context.Container.NodeId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A field with its border box in the top-level page's viewport, in device px; empty without a box.</summary>
    private LoginField LoginFieldOf(BrowsingContext context, Element field, LoginFieldKind kind)
    {
        var bounds = default(BoxRect);
        if (InspectorData.BoxModel(_id, 0, 0, field, context.Fragments) is { Found: true, Border: var box }
            && ViewportOrigin(context) is { } origin)
        {
            bounds = new BoxRect((float)((origin.X + box.X - context.Scroll.X) * DeviceScale), (float)((origin.Y + box.Y - context.Scroll.Y) * DeviceScale),
                box.Width * DeviceScale, box.Height * DeviceScale);
        }

        return new LoginField(field.NodeId.ToString(System.Globalization.CultureInfo.InvariantCulture), kind, field.GetAttribute("autocomplete"), bounds);
    }

    private void ReportFocusedLoginField()
    {
        var focused = (_focusedContext ?? _top).Input.Focused;
        if (focused == _reportedFocus)
        {
            return;
        }

        _reportedFocus = focused;
        if (focused is null)
        {
            return;
        }

        foreach (var (id, group) in _loginGroups)
        {
            var kind = focused == group.Username ? LoginFieldKind.Username
                : group.Passwords.FirstOrDefault(p => p.Field == focused) is { Field: not null } password ? password.Kind
                : (LoginFieldKind?)null;
            if (kind is { } found && group.Context.Document is { } document)
            {
                Publish(new LoginFieldFocused(_id, id, document.Origin.Serialize(), LoginFieldOf(group.Context, focused, found)));
                return;
            }
        }
    }

    /// <summary>The person changed a field (typed, pasted, deleted): a login form's field remembers the value; :autofill ends.</summary>
    private void NoteLoginInput(Element field)
    {
        field.SetState(ElementState.Autofill, false);
        if (IsPasswordField(field) || IsUsernameCandidate(field))
        {
            _enteredLoginValues[field] = new EnteredValue(TextFields.StateOf(field).Value, GroupOf(field));
            HideEnteredPasswords();
        }
    }

    // The Network log leaves out the request bodies that carry an entered password (#1392).
    private void HideEnteredPasswords() => Network.HideBodiesWith(
        [.. _enteredLoginValues.Where(e => IsPasswordField(e.Key) && e.Value.Value.Length > 0).Select(e => e.Value.Value)]);

    private LoginGroup? GroupOf(Element field) =>
        _loginGroups.Values.FirstOrDefault(g => g.Username == field || g.Passwords.Any(p => p.Field == field));

    /// <summary>The value of a field if the person entered it or the host filled it, else null (a script set it, or it is empty).</summary>
    private string? EnteredValueOf(Element field) =>
        _enteredLoginValues.TryGetValue(field, out var entered) && field.FormState?.Value is { Length: > 0 } value && value == entered.Value
            ? value : null;

    /// <summary>A form was submitted (after its submit event and the CSP check): reports a login if it is a login form.</summary>
    private void SubmittedLogin(BrowsingContext context, Element form, string actionUrl)
    {
        if (context.Document is not { } document || FindLoginGroups(context, document).FirstOrDefault(g => g.Container == form) is not { } group)
        {
            return;
        }

        ReportLogin(group, actionUrl);
    }

    /// <summary>Reports the login of <paramref name="group"/> once per entered password; nothing without one.</summary>
    private void ReportLogin(LoginGroup group, string actionUrl)
    {
        if (group.Context.Document is not { } document)
        {
            return;
        }

        string? current = null;
        string? fresh = null;
        var unreported = false;
        foreach (var (field, kind) in group.Passwords)
        {
            if (EnteredValueOf(field) is not { } value)
            {
                continue;
            }

            unreported |= !_enteredLoginValues[field].Reported;
            if (kind == LoginFieldKind.CurrentPassword)
            {
                current ??= value;
            }
            else
            {
                fresh ??= value;
            }
        }

        if (!unreported)
        {
            return;
        }

        foreach (var (field, _) in group.Passwords)
        {
            if (_enteredLoginValues.TryGetValue(field, out var entered))
            {
                entered.Reported = true;
            }
        }

        // The username as the person entered it, or as the server put it into the page (not one a script set).
        var username = group.Username is not { } user ? null
            : EnteredValueOf(user) ?? (user.FormState is { Dirty: true } ? null : Forms.ValueOf(user) is { Length: > 0 } initial ? initial : null);
        var submission = current is not null && fresh is not null ? LoginSubmissionKind.ChangePassword
            : fresh is not null ? LoginSubmissionKind.SignUp
            : LoginSubmissionKind.SignIn;
        Publish(new LoginSubmitted(_id, document.Origin.Serialize(), actionUrl, username, current, fresh, submission, IsSecure(group.Context, document)));
    }

    /// <summary>
    /// A login without form submission: a password field the person typed into was removed from its document or hidden, within
    /// <see cref="LoginRequestWindow"/> after the page started a request.
    /// </summary>
    private void ReportVanishedPasswords()
    {
        if (_enteredLoginValues.Count == 0)
        {
            return;
        }

        foreach (var (field, entered) in _enteredLoginValues.ToList())
        {
            if (entered.Reported || !IsPasswordField(field))
            {
                continue;
            }

            var context = _top.Descendants().FirstOrDefault(c => c.Document == field.NodeDocument);
            var gone = !field.IsConnected
                || context is null
                || InspectorData.BoxModel(_id, 0, 0, field, context.Fragments) is not { Found: true, Border: { Width: > 0, Height: > 0 } };
            if (gone && context is not null && RecentScriptRequest())
            {
                ReportDetachedLogin(context, field);
            }
            else if (!field.IsConnected && context is null)
            {
                // Its document went away (a navigation): nothing to report any more.
                _enteredLoginValues.Remove(field);
            }
        }
    }

    /// <summary>pushState or replaceState in <paramref name="context"/>: a login without form submission, after a request.</summary>
    internal void SameDocumentNavigated(BrowsingContext context)
    {
        if (!RecentScriptRequest())
        {
            return;
        }

        foreach (var (field, entered) in _enteredLoginValues.ToList())
        {
            if (!entered.Reported && IsPasswordField(field) && field.NodeDocument == context.Document)
            {
                ReportDetachedLogin(context, field);
            }
        }
    }

    private bool RecentScriptRequest() =>
        _lastScriptRequest != 0 && Stopwatch.GetElapsedTime(_lastScriptRequest) <= LoginRequestWindow;

    /// <summary>The login of a password field that may no longer be in its form: its group as it was, or the field alone.</summary>
    private void ReportDetachedLogin(BrowsingContext context, Element password)
    {
        var group = (_enteredLoginValues.TryGetValue(password, out var entered) ? entered.Group : null) ?? GroupOf(password)
            ?? new LoginGroup(context, password, false, null, [(password, LoginFieldKind.CurrentPassword)]);
        ReportLogin(group, context.Document?.Url.Href ?? string.Empty);
    }

    /// <summary>
    /// The host's <see cref="FillLogin"/>: sets the username and password of the login form <paramref name="formId"/> as user
    /// input (input and change fire, :autofill matches until the person edits them); the password reads empty from scripts
    /// until the person presses a key or clicks. Refused when the frame's origin is no longer <paramref name="frameOrigin"/>
    /// (it navigated), the origin is opaque or the fields are gone.
    /// </summary>
    public void FillLogin(string formId, string frameOrigin, string? username, string password)
    {
        // An opaque origin (a file, data: or sandboxed document) names no site: a login is never filled into it.
        if (!_loginGroups.TryGetValue(formId, out var group) || group.Context.Document is not { } document
            || document.Origin.IsOpaque || document.Origin.Serialize() != frameOrigin || !group.Container.IsConnected || group.Container.NodeDocument != document
            || group.Passwords.Count == 0)
        {
            return;
        }

        // The password field of a sign-in, else the new password fields (sign-up and its confirmation).
        var targets = group.Passwords.Where(p => p.Kind == LoginFieldKind.CurrentPassword).Select(p => p.Field).ToList();
        if (targets.Count == 0)
        {
            targets = [.. group.Passwords.Select(p => p.Field)];
        }

        if (targets.Any(t => !t.IsConnected || t.NodeDocument != document))
        {
            return;
        }

        if (username is not null && group.Username is { IsConnected: true } user && user.NodeDocument == document && TextFields.IsMutable(user))
        {
            FillField(user, username, hidden: false);
        }

        foreach (var target in targets.Where(TextFields.IsMutable))
        {
            FillField(target, password, hidden: true);
        }

        UpdateCaret();
    }

    private void FillField(Element field, string value, bool hidden)
    {
        var state = TextFields.StateOf(field);
        state.SetValue(value, value.Length);
        state.ValueHiddenFromScript = hidden;
        if (hidden)
        {
            _hiddenFilledPasswords.Add(field);
        }

        _enteredLoginValues[field] = new EnteredValue(value, GroupOf(field));
        HideEnteredPasswords();
        UserChanged(field);
        field.SetState(ElementState.Autofill, true);
        var view = field.NodeDocument.DefaultView;
        field.DispatchEvent(new InputEvent("input")
        {
            Bubbles = true, Composed = true, IsTrusted = true, View = view, InputType = "insertReplacementText",
        });
        field.DispatchEvent(new Event("change") { Bubbles = true, IsTrusted = true });
    }

    /// <summary>The person pressed a key or clicked: the passwords the host filled read as they are from now on.</summary>
    private void RevealFilledPasswords()
    {
        foreach (var field in _hiddenFilledPasswords)
        {
            if (field.FormState is { } state)
            {
                state.ValueHiddenFromScript = false;
            }
        }

        _hiddenFilledPasswords.Clear();
    }
}
