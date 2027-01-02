using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>Custom elements and ElementInternals in the own engine (#1579), as Jint's.</summary>
public sealed class CustomElementsTests
{
    private static string Run(string script) => Run(script, out _);

    private static string Run(string script, out Document document)
    {
        document = new Document(Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException());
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
    public void Reflecting_members_enqueue_reactions_and_documents_and_svg_have_their_interfaces()
    {
        // #1637: translate, contentEditable and htmlFor write their content attributes (attributeChanged), defaultView is the
        // window of the realm's own document, SVG elements are SVGElements, form.elements lists the form's controls.
        Assert.Equal(
            "translate null no|contenteditable null true|for null x|false true x|true true|true true true|2 1 true|article true",
            Run("""
            class Watch extends HTMLElement {
              static observedAttributes = ['translate', 'contenteditable', 'for'];
              attributeChangedCallback(name, oldValue, newValue) { console.log(`${name} ${oldValue} ${newValue}`); }
            }
            customElements.define('watch-el', Watch);
            class WatchLabel extends HTMLLabelElement {
              static observedAttributes = ['for'];
              attributeChangedCallback(name, oldValue, newValue) { console.log(`${name} ${oldValue} ${newValue}`); }
            }
            customElements.define('watch-label', WatchLabel, { extends: 'label' });
            const element = document.createElement('watch-el');
            element.translate = false;
            element.contentEditable = 'true';
            const label = document.createElement('label', { is: 'watch-label' });
            label.htmlFor = 'x';
            console.log(`${element.translate} ${element.isContentEditable} ${label.htmlFor}`);
            console.log(`${document.defaultView === window} ${document.defaultView.document === document}`);
            const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
            const circle = document.createElementNS('http://www.w3.org/2000/svg', 'circle');
            console.log(`${svg instanceof SVGSVGElement} ${circle instanceof SVGElement} ${!(circle instanceof HTMLElement)}`);
            const form = document.createElement('form');
            form.append(document.createElement('input'), document.createElement('div'), document.createElement('select'));
            document.body.append(form);
            const fieldset = document.createElement('fieldset');
            fieldset.append(document.createElement('textarea'));
            document.body.append(fieldset);
            console.log(`${form.elements.length} ${fieldset.elements.length} ${form.elements[1].localName === 'select'}`);
            class MyArticle extends HTMLElement {}
            customElements.define('my-article', MyArticle, { extends: 'article' });
            const article = new MyArticle();
            console.log(`${article.localName} ${article instanceof MyArticle}`);
            """));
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
            "ElementInternals|NotSupportedError|button|Accept|true|null|null|true|true|false|1|true|false|Too short|invalid|false|form true|true|ValidityState|form true|NotSupportedError|NotSupportedError",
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
            internals.ariaLabel = 'Accept';
            console.log(internals.ariaLabel);
            internals.ariaChecked = 'true';
            console.log(internals.ariaChecked);
            internals.ariaChecked = null;
            console.log(internals.ariaChecked);
            console.log(internals.ariaLabelledByElements);
            internals.ariaLabelledByElements = [document.body];
            console.log(internals.ariaLabelledByElements[0] === document.body);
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
            internals.setFormValue('value', 'restore');
            const file = document.createElement('form-el');
            file.id = 'file';
            theForm.append(file);
            const data = new FormData();
            data.append('name', 'Ada');
            data.append('upload', new File(['hi'], 'a.txt', { type: 'text/plain', lastModified: 7 }));
            file.internals.setFormValue(data);
            class Plain extends HTMLElement { static disabledFeatures = ['internals']; }
            customElements.define('plain-el', Plain);
            try { new Plain().attachInternals(); } catch (e) { console.log(e.name); }
            try { document.createElement('div').attachInternals(); } catch (e) { console.log(e.name); }
            """, out var document));

        // setFormValue reaches the element: the value and the state, and a FormData's entries with its file (#1579).
        var elements = FormValidation.Descendants(document).Where(e => e.LocalName == "form-el").ToList();
        var internals = elements[0].Internals!;
        Assert.Equal("value", internals.SubmissionValue!.Text);
        Assert.Equal("restore", internals.State!.Text);
        var entries = elements[1].Internals!.SubmissionValue!.Entries!;
        Assert.Equal(["name", "upload"], entries.Select(entry => entry.Name));
        Assert.Equal("Ada", entries[0].Value);
        Assert.Equal(("a.txt", "text/plain", 7L, "hi"), (entries[1].File!.Name, entries[1].File!.Type, entries[1].File!.LastModified,
            System.Text.Encoding.UTF8.GetString(entries[1].File!.Bytes)));
        // Without a state the value is the state.
        Assert.Equal(["name", "upload"], elements[1].Internals!.State!.Entries!.Select(entry => entry.Name));
    }
}
