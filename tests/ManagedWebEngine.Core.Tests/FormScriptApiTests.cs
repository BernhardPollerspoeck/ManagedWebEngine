using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Net.HttpClient;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The form API for scripts on the built-in controls (#1315), with the real parser, Jint and the engine's form logic: the page's
/// script writes what it sees to the console, the submissions come out as <see cref="FormSubmitted"/>.
/// </summary>
public sealed class FormScriptApiTests
{
    private const string Style = "<style>body{margin:0;font:16px sans-serif}.a{position:absolute;left:10px;margin:0;box-sizing:border-box}</style>";

    private static LocalHttpServer Server(string page) => LocalHttpServer.Respond(request => request.Target switch
    {
        "/form" => LocalHttpServer.Response("HTTP/1.1 200 OK", Style + page, ("Content-Type", "text/html; charset=utf-8")),
        _ => LocalHttpServer.Response("HTTP/1.1 200 OK", "<p>" + request.Method + " " + request.Target, ("Content-Type", "text/html")),
    });

    // Runs run() of the page after it loaded and returns the console line it writes with the prefix.
    private static async Task<string> RunAsync(Session session, string prefix)
    {
        await session.SendAsync(new EvaluateScript(TextSelectionTests.Page, 1, "run()", false, false, null));
        return await ResultAsync(session, prefix);
    }

    // The console line that starts with the prefix, without it; an uncaught error of the page's script ends the wait with its text.
    private static async Task<string> ResultAsync(Session session, string prefix)
    {
        var text = (await session.ReadUntilAsync<ConsoleMessage>(m => m.Text.StartsWith(prefix, StringComparison.Ordinal)
            || m.Text.Contains("Error", StringComparison.Ordinal))).Text;
        return text.StartsWith(prefix, StringComparison.Ordinal) ? text[prefix.Length..] : text;
    }

    [Fact]
    public async Task Form_elements_fieldset_elements_form_owner_named_items_and_labels()
    {
        await using var session = await Session.OpenAsync("""
            <form id="f">
              <fieldset id="fs" disabled><legend><input name="inLegend"></legend><input name="inside"></fieldset>
              <input type="radio" name="r" value="a"><input type="radio" name="r" value="b" checked>
              <label id="l1" for="t">T</label><input id="t" name="t">
              <label id="l2"><input id="wrapped" name="w"></label>
              <input type="hidden" name="h">
              <input type="image" name="img">
              <output name="o"></output>
            </form>
            <input id="outside" name="x" form="f">
            <form id="g"><input name="y"></form>
            <script>
              function run() {
              const f = document.getElementById('f');
              const $ = (selector) => document.querySelector(selector);
              const r = [];
              r.push([...f.elements].map(e => e.name || e.id).join(','), f.elements.length, f.length);
              r.push(f.elements === f.elements, f.elements instanceof HTMLFormControlsCollection, f.elements instanceof HTMLCollection);
              const fs = $('#fs');
              r.push(fs.elements.length, fs.type, fs.form === f, fs.willValidate, fs.checkValidity());
              r.push($('[name=inside]').willValidate, $('[name=inLegend]').willValidate, $('[name=inside]').matches(':disabled'));
              r.push($('#outside').form === f, $('[name=y]').form.id, $('[name=o]').form === f, $('[name=img]').form === f);
              const radios = f.elements.namedItem('r');
              r.push(radios instanceof RadioNodeList, radios.length, radios.value, f.elements.r === radios || f.elements.r.length);
              radios.value = 'a';
              r.push($('[value=a]').checked, $('[value=b]').checked, radios.value);
              r.push(f.elements.t === $('#t'), f.elements.namedItem('nothing'), f.elements.x === $('#outside'));
              const t = $('#t');
              r.push(t.labels.length, t.labels[0].id, $('#wrapped').labels[0].id, t.labels === t.labels, $('[name=h]').labels);
              const extra = document.createElement('label');
              extra.htmlFor = 't';
              document.body.append(extra);
              r.push(t.labels.length, $('#l1').control === t, $('#l2').control.id, $('#l1').htmlFor, $('#l1').form === f, extra.form === f);
              console.log('result ' + JSON.stringify(r));
              }
            </script>
            """, scripts: true);

        Assert.Equal("""
            ["fs,inLegend,inside,r,r,t,w,h,o,x",10,10,true,true,true,2,"fieldset",true,false,true,false,true,true,true,"g",true,true,true,2,"b",2,true,false,"a",true,null,true,1,"l1","l2",true,null,2,true,"wrapped","t",true,true]
            """, await RunAsync(session, "result "));
    }

    [Fact]
    public async Task The_constraint_validation_api_reports_validity_states_messages_and_invalid_events()
    {
        await using var session = await Session.OpenAsync("""
            <form id="f">
              <input id="req" required>
              <input id="num" type="number" min="5" max="10" step="2" value="4">
              <input id="big" type="number" max="10" value="12">
              <input id="text" type="number" value="abc">
              <input id="mail" type="email" value="x">
              <input id="pat" pattern="[a-z]+" value="A1">
              <input id="short" minlength="3">
              <input id="long" maxlength="2">
              <input id="ok" value="fine">
              <input id="hidden" type="hidden">
              <button id="plain" type="button">B</button>
            </form>
            <script>
              function run() {
              const $ = (id) => document.getElementById(id);
              const r = [];
              $('short').value = 'ab';
              $('long').value = 'abcd';
              const v = (id) => Object.entries(Object.getOwnPropertyDescriptors(ValidityState.prototype))
                .filter(([name, d]) => d.get && $(id).validity[name] === true).map(([name]) => name).join('+');
              r.push(v('req'), v('num'), v('big'), v('text'), v('mail'), v('pat'), v('short'), v('long'), v('ok'));
              r.push($('req').validationMessage, $('ok').validationMessage, $('req').validity === $('req').validity);
              r.push($('ok').willValidate, $('hidden').willValidate, $('plain').willValidate);
              let invalid = [];
              document.addEventListener('invalid', e => invalid.push(e.target.id + (e.cancelable ? '!' : '')), true);
              r.push($('f').checkValidity(), invalid.join(','));
              invalid = [];
              r.push($('ok').checkValidity(), $('req').checkValidity(), invalid.join(','));
              $('ok').setCustomValidity('Nope');
              r.push(v('ok'), $('ok').validationMessage, $('ok').matches(':invalid'), $('ok').checkValidity());
              $('ok').setCustomValidity('');
              r.push(v('ok'), $('ok').matches(':valid'));
              $('hidden').setCustomValidity('ignored');
              // A custom message is a custom error even on a control barred from validation, which still validates.
              r.push($('hidden').validity.valid, $('hidden').validity.customError, $('hidden').validationMessage, $('hidden').checkValidity());
              let cancelReq = true;
              $('req').addEventListener('invalid', e => { if (cancelReq) e.preventDefault(); });
              r.push($('req').reportValidity(), document.activeElement === $('req'));
              // Not canceled: the engine shows the bubble at the control and focuses it.
              cancelReq = false;
              r.push($('req').reportValidity(), document.activeElement.id);
              // The form's reportValidity: an invalid event at every invalid control, the first one not canceled is reported.
              cancelReq = true;
              invalid = [];
              r.push($('f').reportValidity(), invalid.join(','), document.activeElement.id);
              console.log('result ' + JSON.stringify(r));
              }
            </script>
            """, scripts: true);

        Assert.Equal("""
            ["valueMissing","rangeUnderflow+stepMismatch","rangeOverflow","badInput","typeMismatch","patternMismatch","tooShort","tooLong","valid","Please fill in this field.","",true,true,false,false,false,"req!,num!,big!,text!,mail!,pat!,short!,long!",true,false,"req!","customError","Nope",true,false,"valid",true,false,true,"",true,false,false,false,"req",false,"req!,num!,big!,text!,mail!,pat!,short!,long!","num"]
            """, await RunAsync(session, "result "));
    }

    [Fact]
    public async Task Request_submit_validates_and_fires_submit_while_submit_does_neither_and_a_custom_error_blocks_the_click()
    {
        await using var server = Server("""
            <form id="f" action="/echo">
              <input id="field" name="q" value="v">
              <button id="go" name="go" value="1" class="a" style="top:40px;width:60px;height:24px">Go</button>
            </form>
            <button id="request" class="a" style="top:80px;width:60px;height:24px">R</button>
            <button id="plain" class="a" style="top:120px;width:60px;height:24px">S</button>
            <script>
              const f = document.getElementById('f');
              const field = document.getElementById('field');
              field.setCustomValidity('Not this one');
              field.addEventListener('invalid', () => console.log('invalid'));
              // A requestSubmit() inside the submit listener does nothing while the form fires its submission events.
              f.addEventListener('submit', () => { console.log('submit'); f.requestSubmit(); });
              document.getElementById('request').onclick = () => {
                try { f.requestSubmit(document.getElementById('request')); } catch (e) { console.log('error ' + e.name); }
                f.requestSubmit();
                console.log('requested');
                field.setCustomValidity('');
                f.requestSubmit(document.getElementById('go'));
              };
              document.getElementById('plain').onclick = () => { field.setCustomValidity('Again'); console.log('submitted'); f.submit(); };
            </script>
            """);
        await using var session = await Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/form"), scripts: true);

        // A custom validity message makes the control invalid for the submission: an invalid event and no request.
        await session.ClickAsync(40, 52, 1000);
        Assert.Equal(string.Empty, await ResultAsync(session, "invalid"));
        Assert.DoesNotContain((await session.SyncAsync()).OfType<FormSubmitted>(), _ => true);

        await session.ClickAsync(40, 92, 2000);
        Assert.Equal("NotFoundError", await ResultAsync(session, "error "));
        Assert.Equal(string.Empty, await ResultAsync(session, "invalid"));
        Assert.Equal(string.Empty, await ResultAsync(session, "submit"));
        var requested = (await session.SyncAsync()).OfType<FormSubmitted>().Single();
        Assert.Equal(server.Url("/echo?q=v&go=1"), requested.Url);

        // submit(): no validation, no submit event.
        await session.ClickAsync(40, 132, 3000);
        Assert.Equal(string.Empty, await ResultAsync(session, "submitted"));
        var messages = await session.SyncAsync();
        Assert.Equal(server.Url("/echo?q=v"), messages.OfType<FormSubmitted>().Single().Url);
        Assert.DoesNotContain(messages.OfType<ConsoleMessage>(), m => m.Text is "submit" or "invalid");
    }

    [Fact]
    public async Task Reset_fires_reset_and_form_data_takes_the_engines_entry_list()
    {
        await using var session = await Session.OpenAsync("""
            <form id="f">
              <input name="a" value="start">
              <input type="checkbox" name="c" checked>
              <input type="hidden" name="_charset_">
              <fieldset disabled><input name="off" value="no"></fieldset>
              <button id="b" name="btn" value="pressed">B</button>
              <button id="other" name="other" value="no">O</button>
            </form>
            <input name="outside" value="o" form="f">
            <form id="g"><button id="foreign">F</button></form>
            <script>
              function run() {
              const f = document.getElementById('f');
              const r = [];
              const entries = (fd) => [...fd].map(([n, v]) => n + '=' + v).join('&');
              r.push(entries(new FormData(f)), entries(new FormData(f, document.getElementById('b'))));
              try { new FormData(f, document.getElementById('foreign')); } catch (e) { r.push(e.name); }
              try { new FormData(f, f.elements.a); } catch (e) { r.push(e.name); }
              f.elements.a.value = 'changed';
              f.elements.c.checked = false;
              let resets = 0;
              f.addEventListener('reset', (e) => { resets++; if (resets === 1) e.preventDefault(); });
              f.reset();
              r.push(resets, f.elements.a.value, f.elements.c.checked);
              f.reset();
              r.push(resets, f.elements.a.value, f.elements.c.checked);
              // A reset() inside a reset listener does nothing: the form is locked for reset.
              let nested = 0;
              f.onreset = () => { nested++; f.reset(); };
              f.reset();
              r.push(nested);
              console.log('result ' + JSON.stringify(r));
              }
            </script>
            """, scripts: true);

        Assert.Equal("""
            ["a=start&c=on&_charset_=UTF-8&outside=o","a=start&c=on&_charset_=UTF-8&btn=pressed&outside=o","NotFoundError","TypeError",1,"changed",false,2,"start",true,1]
            """, await RunAsync(session, "result "));
    }
}
