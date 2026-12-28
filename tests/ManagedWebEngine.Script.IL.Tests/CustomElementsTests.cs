using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>Custom elements and ElementInternals in the own engine (#1579), as Jint's.</summary>
public sealed class CustomElementsTests
{
    private static string Run(string script)
    {
        var document = new Document(Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException());
        var html = document.AppendChild(document.CreateElement("html"));
        html.AppendChild(document.CreateElement("head"));
        html.AppendChild(document.CreateElement("body"));
        var host = new TestHost();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("https://example.test/page.html", host) { Document = document });
        var result = realm.Evaluate(new ScriptSource(script, "custom-elements.js"));
        Assert.True(result.Error is null, result.Error?.Message);
        host.RunEventLoop(realm);
        return string.Join("|", host.Lines);
    }

    [Fact]
    public void Define_upgrades_and_runs_the_lifecycle_callbacks()
    {
        Assert.Equal(
            "early|construct|connected|true|my-el|true|attr title null a|disconnected|connected|disconnected|construct|true|TypeError|SyntaxError|NotSupportedError|defined true",
            Run("""
            const early = document.createElement('my-el');
            document.body.append(early);
            console.log(early instanceof HTMLElement && !(early.constructor.name === 'MyEl') ? 'early' : 'wrong');
            customElements.whenDefined('my-el').then(c => console.log('defined ' + (c === MyEl)));
            class MyEl extends HTMLElement {
              static observedAttributes = ['title'];
              constructor() { super(); console.log('construct'); }
              connectedCallback() { console.log('connected'); }
              disconnectedCallback() { console.log('disconnected'); }
              attributeChangedCallback(name, oldValue, newValue) { console.log(`attr ${name} ${oldValue} ${newValue}`); }
            }
            customElements.define('my-el', MyEl);
            console.log(early instanceof MyEl);
            console.log(customElements.getName(MyEl));
            console.log(customElements.get('my-el') === MyEl);
            early.setAttribute('title', 'a');
            early.setAttribute('lang', 'b');
            const other = document.createElement('div');
            document.body.append(other);
            other.append(early);
            early.remove();
            const made = document.createElement('my-el');
            console.log(made instanceof MyEl);
            try { new HTMLElement(); } catch (e) { console.log(e.name); }
            try { customElements.define('nodash', class extends HTMLElement {}); } catch (e) { console.log(e.name); }
            try { customElements.define('my-el', class extends HTMLElement {}); } catch (e) { console.log(e.name); }
            """));
    }

    [Fact]
    public void Customized_built_ins_and_failed_constructors()
    {
        Assert.Equal("P|true|fancy-p|error Uncaught Error: boom|Uncaught Error: boom|HTMLUnknownElement|true|construct|true", Run("""
            window.addEventListener('error', e => console.log('error ' + e.message));
            class FancyP extends HTMLParagraphElement {}
            customElements.define('fancy-p', FancyP, { extends: 'p' });
            const p = document.createElement('p', { is: 'fancy-p' });
            console.log(p.tagName);
            console.log(p instanceof FancyP);
            console.log(new FancyP().getAttribute('is') ?? 'fancy-p');
            customElements.define('bad-el', class extends HTMLElement { constructor() { super(); throw new Error('boom'); } });
            const bad = document.createElement('bad-el');
            console.log(Object.prototype.toString.call(bad).slice(8, -1));
            const host = document.createElement('div');
            const late = document.createElement('late-el');
            host.append(late);
            customElements.define('late-el', class extends HTMLElement { constructor() { super(); console.log('construct'); } });
            console.log(!(late instanceof customElements.get('late-el')));
            customElements.upgrade(host);
            console.log(late instanceof customElements.get('late-el'));
            """));
    }

    [Fact]
    public void Element_internals_reflect_states_validity_and_the_form()
    {
        Assert.Equal(
            "ElementInternals|NotSupportedError|button|true|false|1|true|false|Too short|invalid|false|form true|true|ValidityState|NotSupportedError|NotSupportedError",
            Run("""
            class FormEl extends HTMLElement {
              static formAssociated = true;
              constructor() { super(); this.internals = this.attachInternals(); }
              formAssociatedCallback(form) { console.log('form ' + (form === window.theForm)); }
            }
            customElements.define('form-el', FormEl);
            const el = document.createElement('form-el');
            const internals = el.internals;
            console.log(Object.prototype.toString.call(internals).slice(8, -1));
            try { el.attachInternals(); } catch (e) { console.log(e.name); }
            internals.role = 'button';
            console.log(internals.role);
            internals.states.add('checked');
            console.log(internals.states.has('checked'));
            console.log(internals.states.has('open'));
            console.log(internals.states.size);
            console.log(internals.validity.valid);
            internals.setValidity({ tooShort: true }, 'Too short');
            console.log(internals.validity.valid);
            console.log(internals.validationMessage);
            el.addEventListener('invalid', () => console.log('invalid'));
            console.log(internals.checkValidity());
            window.theForm = document.createElement('form');
            document.body.append(theForm);
            theForm.append(el);
            console.log(internals.form === theForm);
            console.log(internals.validity instanceof ValidityState ? 'ValidityState' : 'other');
            internals.setFormValue('value');
            class Plain extends HTMLElement { static disabledFeatures = ['internals']; }
            customElements.define('plain-el', Plain);
            try { new Plain().attachInternals(); } catch (e) { console.log(e.name); }
            try { document.createElement('div').attachInternals(); } catch (e) { console.log(e.name); }
            """));
    }
}
