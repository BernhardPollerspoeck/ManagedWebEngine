using System.Text;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.Jint;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Form-associated custom elements and ElementInternals (#1307) through the real stack: attachInternals and its rules, the four
/// form callbacks in reaction order, form.elements and fieldset.elements, labels, validity, :state(), new FormData(form), and
/// the engine's submission (GET, POST, multipart with a File) and reset of a form with such elements.
/// </summary>
public sealed class FormAssociatedCustomElementTests
{
    private const string Page = """
        <!DOCTYPE html>
        <html><head><title>t</title></head>
        <body><form id="f"><fieldset id="fs"><label id="l1">Name <x-field id="one" name="n"></x-field></label></fieldset>
        <input name="i" id="i"></form><label id="l2" for="one">Other</label><x-field id="out" form="f" name="o"></x-field>
        <x-plain id="plain"></x-plain><button is="x-button" id="b">b</button></body></html>
        """;

    private const string Field = """
        class XField extends HTMLElement {
          static formAssociated = true;
          static observedAttributes = ['disabled'];
          constructor() { super(); this.internals = this.attachInternals(); }
          connectedCallback() { log('connected', this.id); }
          disconnectedCallback() { log('disconnected', this.id); }
          attributeChangedCallback(name, oldValue, newValue) { log(`attribute ${name}=${newValue}`); }
          formAssociatedCallback(form) { log('formAssociated', this.id, form && form.id); }
          formDisabledCallback(disabled) { log('formDisabled', this.id, disabled); }
          formResetCallback() { log('formReset', this.id); }
        }

        """;

    [Fact]
    public void AttachInternals_works_once_for_autonomous_custom_elements_only()
    {
        var log = Run("""
            function attempt(name, f) { try { f(); log(name, 'ok'); } catch (e) { log(name, e.name); } }
            customElements.define('x-field', class extends HTMLElement { static formAssociated = true; });
            customElements.define('x-plain', class extends HTMLElement {});
            customElements.define('x-closed', class extends HTMLElement { static disabledFeatures = ['internals']; });
            customElements.define('x-button', class extends HTMLButtonElement {}, { extends: 'button' });
            const field = document.getElementById('one');
            const internals = field.attachInternals();
            log('internals', internals instanceof ElementInternals, internals.form.id);
            attempt('twice', () => field.attachInternals());
            attempt('customized built-in', () => document.getElementById('b').attachInternals());
            attempt('not defined', () => document.createElement('x-unknown').attachInternals());
            attempt('built-in', () => document.createElement('div').attachInternals());
            attempt('disabledFeatures', () => document.createElement('x-closed').attachInternals());
            const plain = document.getElementById('plain').attachInternals();
            attempt('form of a plain element', () => plain.form);
            attempt('setFormValue of a plain element', () => plain.setFormValue('x'));
            plain.states.add('open');
            plain.role = 'switch';
            plain.ariaChecked = 'true';
            log('plain', plain.states.has('open'), plain.role, plain.ariaChecked, plain.ariaLabel, plain.shadowRoot);
            """);

        Assert.Equal(
        [
            "internals true f",
            "twice NotSupportedError",
            "customized built-in NotSupportedError",
            "not defined NotSupportedError",
            "built-in NotSupportedError",
            "disabledFeatures NotSupportedError",
            "form of a plain element NotSupportedError",
            "setFormValue of a plain element NotSupportedError",
            "plain true switch true null null",
        ], log);
    }

    [Fact]
    public void The_form_callbacks_run_in_custom_element_reaction_order()
    {
        var log = Run(Field + """
            customElements.define('x-field', XField);
            const one = document.getElementById('one');
            log('-- fieldset disabled');
            document.getElementById('fs').disabled = true;
            log('-- own disabled');
            one.setAttribute('disabled', '');
            document.getElementById('fs').disabled = false;
            one.removeAttribute('disabled');
            log('-- moved');
            one.remove();
            document.getElementById('f').appendChild(one);
            """);

        Assert.Equal(
        [
            "connected one",
            "formAssociated one f",
            "connected out",
            "formAssociated out f",
            "-- fieldset disabled",
            "formDisabled one true",
            "-- own disabled",
            "attribute disabled=",
            "attribute disabled=null",
            "formDisabled one false",
            "-- moved",
            "disconnected one",
            "formAssociated one null",
            "connected one",
            "formAssociated one f",
        ], log);
    }

    [Fact]
    public void Form_and_fieldset_elements_list_them_and_labels_name_them()
    {
        var log = Run(Field + """
            customElements.define('x-field', XField);
            const form = document.getElementById('f');
            log('form', Array.from(form.elements, e => e.id || e.localName).join(','), form.elements.namedItem('o').id,
                form.elements === form.elements);
            log('fieldset', Array.from(document.getElementById('fs').elements, e => e.id).join(','));
            const internals = document.getElementById('one').internals;
            log('labels', Array.from(internals.labels, l => l.id).join(','), document.getElementById('out').internals.labels.length);
            """);

        Assert.Contains("form fs,one,i,out out true", log);
        Assert.Contains("fieldset one", log);
        Assert.Contains("labels l1,l2 0", log);
    }

    [Fact]
    public void SetValidity_makes_it_invalid_with_its_message_and_anchor_and_reportValidity_fires_invalid()
    {
        var log = Run(Field + """
            customElements.define('x-field', XField);
            const one = document.getElementById('one');
            const internals = one.internals;
            const inner = one.attachShadow({ mode: 'open' }).appendChild(document.createElement('input'));
            log('start', internals.willValidate, internals.validity.valid, one.matches(':valid'));
            try { internals.setValidity({ valueMissing: true }); } catch (e) { log('no message', e.name); }
            try { internals.setValidity({ valueMissing: true }, 'Fill', document.body); } catch (e) { log('foreign anchor', e.name); }
            internals.setValidity({ valueMissing: true, customError: true }, 'Fill\r\nin', inner);
            log('invalid', internals.validity.valid, internals.validity.valueMissing, internals.validity.customError,
                internals.validity.tooLong, JSON.stringify(internals.validationMessage), one.matches(':invalid'));
            one.addEventListener('invalid', e => log('event', e.type, e.cancelable));
            log('checkValidity', internals.checkValidity(), internals.reportValidity());
            document.getElementById('fs').disabled = true;
            log('disabled', internals.willValidate, internals.checkValidity(), JSON.stringify(internals.validationMessage),
                one.matches(':disabled'), one.matches(':invalid'));
            document.getElementById('fs').disabled = false;
            internals.setValidity({});
            log('valid again', internals.validity.valid, one.matches(':valid'));
            """);

        Assert.Equal(
        [
            "start true true true",
            "no message TypeError",
            "foreign anchor NotFoundError",
            "invalid false true true false \"Fill\\nin\" true",
            "event invalid true",
            "event invalid true",
            "checkValidity false false",
            "disabled false true \"\" true false",
            "valid again true true",
        ], log.Where(line => !line.StartsWith("connected", StringComparison.Ordinal) && !line.StartsWith("form", StringComparison.Ordinal)));
    }

    [Fact]
    public void States_match_state_and_form_data_takes_the_form_value()
    {
        var log = Run(Field + """
            customElements.define('x-field', XField);
            const one = document.getElementById('one');
            const states = one.internals.states;
            states.add('checked').add('big');
            log('states', one.matches(':state(checked)'), one.matches(':state(big):state(checked)'), states.size, [...states].join(','));
            states.delete('big');
            log('after delete', one.matches(':state(big)'), [...states.entries()].join(';'));
            one.internals.setFormValue('hello');
            const multi = new FormData();
            multi.append('a', '1');
            multi.append('f', new File(['x'], 'x.txt'));
            document.getElementById('out').internals.setFormValue(multi);
            document.getElementById('i').value = 'iv';
            log('form data', [...new FormData(document.getElementById('f'))].map(([n, v]) => n + '=' + (v instanceof File ? 'File:' + v.name : v)).join('&'));
            one.internals.setFormValue(null);
            log('null', new FormData(document.getElementById('f')).has('n'));
            """);

        Assert.Contains("states true true 2 checked,big", log);
        Assert.Contains("after delete false checked,checked", log);
        Assert.Contains("form data n=hello&i=iv&a=1&f=File:x.txt", log);
        Assert.Contains("null false", log);
    }

    [Fact]
    public async Task A_get_form_submits_string_and_form_data_values_but_not_null_or_disabled_ones()
    {
        await using var server = EchoServer("""
            <form action="/echo" method="get">
              <x-field name="title" value="v t"></x-field>
              <x-field name="off" value="no" disabled></x-field>
              <x-multi></x-multi>
              <x-field name="none"></x-field>
              <button class="a" style="top:0;width:60px;height:24px">Go</button>
            </form>
            <script>
            customElements.define('x-field', class extends HTMLElement {
              static formAssociated = true;
              constructor() { super(); const value = this.getAttribute('value'); this.attachInternals().setFormValue(value); }
            });
            customElements.define('x-multi', class extends HTMLElement {
              static formAssociated = true;
              constructor() { super(); const data = new FormData(); data.append('a', '1'); data.append('b', '2'); this.attachInternals().setFormValue(data); }
            });
            </script>
            """);
        await using var session = await Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/form"), scripts: true);

        await session.ClickAsync(40, 12, 1000);
        var form = (await session.SyncAsync()).OfType<FormSubmitted>().SingleOrDefault();

        Assert.NotNull(form);
        Assert.Equal((server.Url("/echo?title=v+t&a=1&b=2"), "GET"), (form.Url, form.Method));
    }

    [Theory]
    [InlineData("application/x-www-form-urlencoded")]
    [InlineData("multipart/form-data")]
    public async Task A_post_form_submits_a_file_value_as_a_file_part_and_reset_calls_formResetCallback(string enctype)
    {
        await using var server = EchoServer($$"""
            <form action="/echo" method="post" enctype="{{enctype}}">
              <x-file name="doc"></x-file>
              <button class="a" style="top:0;width:60px;height:24px">Go</button>
              <button type="reset" class="a" style="top:40px;width:60px;height:24px">Reset</button>
            </form>
            <script>
            customElements.define('x-file', class extends HTMLElement {
              static formAssociated = true;
              constructor() { super(); this.attachInternals().setFormValue(new File(['hello'], 'a.txt', { type: 'text/plain' })); }
              formResetCallback() { console.log('formReset ' + this.getAttribute('name')); }
            });
            </script>
            """);
        await using var session = await Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/form"), scripts: true);

        await session.ClickAsync(40, 52, 500);
        Assert.Contains((await session.SyncAsync()).OfType<ConsoleMessage>(), m => m.Text == "formReset doc");
        await session.ClickAsync(40, 12, 1000);
        var form = (await session.SyncAsync()).OfType<FormSubmitted>().SingleOrDefault();

        Assert.NotNull(form);
        Assert.Equal("POST", form.Method);
        var body = Encoding.UTF8.GetString(form.Body!);
        if (enctype == "multipart/form-data")
        {
            var boundary = form.ContentType!["multipart/form-data; boundary=".Length..];
            Assert.Equal($"--{boundary}\r\nContent-Disposition: form-data; name=\"doc\"; filename=\"a.txt\"\r\nContent-Type: text/plain\r\n\r\nhello\r\n"
                + $"--{boundary}--\r\n", body);
        }
        else
        {
            Assert.Equal("doc=a.txt", body);
        }
    }

    [Fact]
    public async Task A_label_click_and_reportValidity_focus_the_focus_delegate_of_a_delegatesFocus_element()
    {
        await using var server = EchoServer("""
            <form><label class="a" style="top:0;width:120px;height:24px">Name <x-field></x-field></label></form>
            <script>
            customElements.define('x-field', class extends HTMLElement {
              static formAssociated = true;
              constructor() {
                super();
                this.internals = this.attachInternals();
                const input = this.attachShadow({ mode: 'open', delegatesFocus: true }).appendChild(document.createElement('input'));
                input.addEventListener('focus', () => console.log('inner focus'));
                input.addEventListener('blur', () => console.log('inner blur'));
              }
            });
            </script>
            """);
        await using var session = await Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/form"), scripts: true);

        await session.ClickAsync(20, 12, 1000);
        Assert.Contains((await session.SyncAsync()).OfType<ConsoleMessage>(), m => m.Text == "inner focus");
        await session.ClickAsync(700, 500, 2000);
        await session.SendAsync(new EvaluateScript(TextSelectionTests.Page, 1, """
            const field = document.querySelector('x-field');
            field.internals.setValidity({ valueMissing: true }, 'Fill');
            field.internals.reportValidity();
            """, true, false, null));
        Assert.Contains((await session.SyncAsync()).OfType<ConsoleMessage>(), m => m.Text == "inner focus");
    }

    private static LocalHttpServer EchoServer(string form) => LocalHttpServer.Respond(request => request.Target switch
    {
        "/form" => LocalHttpServer.Response("HTTP/1.1 200 OK",
            "<style>body{margin:0;font:16px sans-serif}.a{position:absolute;left:10px;margin:0;box-sizing:border-box}</style>" + form,
            ("Content-Type", "text/html; charset=utf-8")),
        _ => LocalHttpServer.Response("HTTP/1.1 200 OK", "<p>" + request.Method + " " + request.Target, ("Content-Type", "text/html")),
    });

    [Fact]
    public void A_declarative_root_that_attachShadow_hands_back_stays_available_to_the_internals_of_the_upgraded_element()
    {
        var log = Run("""
            document.body.setHTMLUnsafe('<x-late id="late"><template shadowrootmode="open"><b>x</b></template></x-late>');
            const late = document.getElementById('late');
            const root = late.attachShadow({ mode: 'open' });
            customElements.define('x-late', class extends HTMLElement { constructor() { super(); this.internals = this.attachInternals(); } });
            log('late', root.childNodes.length, late.internals.shadowRoot === root);
            """);

        Assert.Equal(["late 0 true"], log);
    }

    private static List<string> Run(string script)
    {
        var url = Url.TryParse("https://dom.test/page.html", null, out var parsed) ? parsed! : throw new InvalidOperationException();
        var document = new AngleSharpHtmlParser().ParseDocument(Encoding.UTF8.GetBytes(Page), new HtmlParseOptions(url)).Document;
        var cssParser = new AngleSharpCssParser();
        var log = new List<string>();
        using var runner = new ScriptRunner(new JintScriptEngine(), document, new AngleSharpHtmlParser(), cssParser, new AngleSharpStyleEngine(cssParser),
            ScriptLimits.Default, (level, text, _, _) => log.Add(level == ConsoleLevel.Log ? text : $"{level}: {text}"),
            (_, _) => null, (_, _) => null,
            (_, _) => Task.FromException<ScriptResponse>(new InvalidOperationException("No network in this test.")),
            _ => Task.FromResult<ScriptSource?>(null));
        runner.Run(new ScriptSource("function log(...args) { console.log(args.map(String).join(' ')); }\n" + script, url.Href));
        return log;
    }
}
