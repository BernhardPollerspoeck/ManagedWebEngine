using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>Custom elements and ElementInternals on the own engine (#1572), as Jint has them.</summary>
public sealed class CustomElementTests
{
    private static (string Lines, Document Document) Run(string script, Action<Document>? build = null)
    {
        var (realm, host, document) = Start(script, build);
        return (string.Join("|", host.Lines), document);
    }

    /// <summary>A realm over a document with html, head and body: the script ran, and the event loop after it.</summary>
    private static (IScriptRealm Realm, TestHost Host, Document Document) Start(string script, Action<Document>? build = null)
    {
        var document = new Document(Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException());
        var html = document.AppendChild(document.CreateElement("html"));
        html.AppendChild(document.CreateElement("head"));
        html.AppendChild(document.CreateElement("body"));
        build?.Invoke(document);
        var host = new TestHost();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions("https://example.test/page.html", host) { Document = document });
        var result = realm.Evaluate(new ScriptSource(script, "ce.js"));
        Assert.True(result.Error is null, result.Error?.Message);
        host.RunEventLoop(realm);
        return (realm, host, document);
    }

    [Fact]
    public void The_registry_defines_constructs_and_runs_the_lifecycle_callbacks_in_order()
    {
        var (lines, _) = Run("""
            const log = [];
            class XFoo extends HTMLElement {
              static observedAttributes = ['a'];
              constructor() { super(); log.push('ctor'); }
              connectedCallback() { log.push('connected'); }
              disconnectedCallback() { log.push('disconnected'); }
              attributeChangedCallback(name, oldValue, newValue) { log.push(`attr ${name} ${oldValue} ${newValue}`); }
            }
            customElements.whenDefined('x-foo').then(c => console.log('defined ' + (c === XFoo)));
            customElements.define('x-foo', XFoo);
            console.log(customElements.get('x-foo') === XFoo, customElements.getName(XFoo), customElements.get('x-bar'));
            const el = document.createElement('x-foo');
            console.log(el instanceof XFoo, el instanceof HTMLElement, el.localName);
            el.setAttribute('a', '1');
            el.setAttribute('b', '2');
            document.body.appendChild(el);
            el.remove();
            const direct = new XFoo();
            console.log(direct.localName, direct instanceof XFoo);
            console.log(log.join(','));
            for (const [call, message] of [
              [() => customElements.define('x-foo', class extends HTMLElement {}), 'NotSupportedError'],
              [() => customElements.define('nodash', class extends HTMLElement {}), 'SyntaxError'],
              [() => customElements.define('x-baz', () => {}), 'TypeError'],
              [() => new HTMLElement(), 'TypeError'],
            ]) {
              try { call(); console.log('no error'); } catch (e) { console.log(e.name === message); }
            }
            customElements.whenDefined('nodash').catch(e => console.log('rejected ' + e.name));
            """);
        Assert.Equal("true x-foo undefined|true true x-foo|x-foo true"
            + "|ctor,attr a null 1,connected,disconnected,ctor|true|true|true|true|defined true|rejected SyntaxError", lines);
    }

    [Fact]
    public void Existing_elements_are_upgraded_and_customized_built_ins_extend_their_interface()
    {
        var (lines, _) = Run("""
            const pending = document.body.firstChild;
            console.log(pending.localName, pending instanceof HTMLElement, typeof pending.hello);
            class XUp extends HTMLElement {
              constructor() { super(); this.made = true; }
              hello() { return 'hi ' + this.getAttribute('a'); }
              connectedCallback() { console.log('connected ' + this.made); }
            }
            customElements.define('x-up', XUp);
            console.log(pending instanceof XUp, pending.hello());
            const detached = document.createElement('x-late');
            class XLate extends HTMLElement { constructor() { super(); console.log('late ctor'); } }
            customElements.define('x-late', XLate);
            console.log(detached instanceof XLate);
            customElements.upgrade(detached);
            console.log(detached instanceof XLate);
            class FancyButton extends HTMLButtonElement { get fancy() { return true; } }
            customElements.define('fancy-button', FancyButton, { extends: 'button' });
            const button = document.createElement('button', { is: 'fancy-button' });
            console.log(button instanceof FancyButton, button instanceof HTMLButtonElement, button.fancy, button.localName);
            class FancySlot extends HTMLSlotElement {}
            customElements.define('fancy-slot', FancySlot, { extends: 'slot' });
            console.log(new FancySlot().localName);
            const clone = pending.cloneNode(false);
            console.log(clone instanceof XUp, clone.made);
            class Bad extends HTMLElement { constructor() { super(); throw new Error('boom'); } }
            customElements.define('x-bad', Bad);
            const failed = document.createElement('x-bad');
            console.log(failed instanceof HTMLUnknownElement);
            """, document =>
        {
            var element = document.CreateElement("x-up");
            element.SetAttribute("a", "1");
            document.Body!.AppendChild(element);
        });
        Assert.Equal("x-up true undefined|connected true|true hi 1|false|late ctor|true|true true true button|slot|true true|Uncaught Error: boom|true", lines);
    }

    [Fact]
    public void Element_internals_give_form_association_validity_states_and_aria()
    {
        var (lines, document) = Run("""
            class XField extends HTMLElement {
              static formAssociated = true;
              constructor() { super(); this.internals = this.attachInternals(); }
              formAssociatedCallback(form) { console.log('form ' + (form && form.localName)); }
              formDisabledCallback(disabled) { console.log('disabled ' + disabled); }
            }
            customElements.define('x-field', XField);
            const form = document.createElement('form');
            document.body.appendChild(form);
            const field = document.createElement('x-field');
            form.appendChild(field);
            const internals = field.internals;
            console.log(Object.prototype.toString.call(internals), internals.form === form, internals.willValidate);
            try { field.attachInternals(); } catch (e) { console.log(e.name); }
            internals.setValidity({ valueMissing: true }, 'Fill it');
            console.log(internals.validity.valueMissing, internals.validity.valid, internals.validationMessage, internals.checkValidity());
            internals.setValidity({});
            console.log(internals.validity.valid, internals.checkValidity());
            try { internals.setValidity({ customError: true }); } catch (e) { console.log(e.name); }
            internals.states.add('open');
            internals.states.add('big');
            console.log(internals.states.has('open'), internals.states.size, [...internals.states].join(), internals.states.delete('big'));
            internals.role = 'checkbox';
            internals.ariaChecked = 'true';
            console.log(internals.role, internals.ariaChecked, internals.ariaLabel);
            internals.setFormValue('v1');
            field.setAttribute('disabled', '');
            class XPlain extends HTMLElement {}
            customElements.define('x-plain', XPlain);
            const plain = new XPlain().attachInternals();
            try { plain.form; } catch (e) { console.log(e.name); }
            try { document.createElement('div').attachInternals(); } catch (e) { console.log(e.name); }
            class XNo extends HTMLElement { static disabledFeatures = ['internals']; }
            customElements.define('x-no', XNo);
            try { new XNo().attachInternals(); } catch (e) { console.log(e.name); }
            class XNoShadow extends HTMLElement { static disabledFeatures = ['shadow']; }
            customElements.define('x-no-shadow', XNoShadow);
            try { new XNoShadow().attachShadow({ mode: 'open' }); } catch (e) { console.log(e.name); }
            console.log(document.createElement('x-other').attachShadow({ mode: 'open' }).mode);
            """);
        Assert.Equal("form form|[object ElementInternals] true true|NotSupportedError|true false Fill it false|true true|TypeError"
            + "|true 2 open,big true|checkbox true null|disabled true|NotSupportedError|NotSupportedError|NotSupportedError|NotSupportedError|open", lines);
        var field = (Element)document.Body!.FirstChild!.FirstChild!;
        Assert.Equal("v1", field.Internals!.SubmissionValue!.Text);
        Assert.True(field.Internals.HasState("open"));
    }

    [Fact]
    public void Adoption_form_reset_report_validity_and_a_shadow_root_against_disabled_shadow_reach_the_script()
    {
        var (realm, host, document) = Start("""
            class XMove extends HTMLElement {
              adoptedCallback(oldDocument, newDocument) {
                console.log('adopted ' + (oldDocument === document) + ' ' + (newDocument === other.ownerDocument) + ' ' + (this.ownerDocument !== document));
              }
            }
            customElements.define('x-move', XMove);
            // A template's content lives in its own inert document: appending there adopts the element.
            const other = document.createElement('template').content;
            other.appendChild(document.createElement('x-move'));
            class XField extends HTMLElement {
              static formAssociated = true;
              constructor() { super(); this.internals = this.attachInternals(); }
              formResetCallback() { console.log('reset ' + this.localName); }
            }
            customElements.define('x-field', XField);
            const field = document.createElement('x-field');
            document.body.appendChild(field);
            field.addEventListener('invalid', e => console.log('invalid ' + e.cancelable));
            field.internals.setValidity({ customError: true }, 'No');
            console.log(field.internals.reportValidity());
            class XShadowed extends HTMLElement { static disabledFeatures = ['shadow']; }
            customElements.define('x-shadowed', XShadowed);
            const shadowed = document.body.firstElementChild;
            console.log(shadowed.localName, shadowed instanceof XShadowed);
            """, document =>
        {
            // An element that has a shadow root before its class with disabledFeatures "shadow" is defined: its upgrade fails.
            var shadowed = document.CreateElement("x-shadowed");
            shadowed.AttachShadow(ShadowRootMode.Open, false, SlotAssignmentMode.Named, false, false);
            document.Body!.AppendChild(shadowed);
        });
        Assert.Equal("adopted true true true|invalid true|false"
            + "|Uncaught NotSupportedError: Failed to upgrade the custom element: it has a shadow root but disabled shadow roots|x-shadowed false",
            string.Join("|", host.Lines));
        var shadowed = (Element)document.Body!.FirstChild!;
        Assert.Equal(CustomElementState.Failed, shadowed.CustomElementState);

        // The form's reset algorithm (Core's) tells the document's reactions outside script: the backup queue's microtask runs it.
        host.Lines.Clear();
        var field = (Element)document.Body.LastChild!;
        document.CustomElementReactions!.FormReset(field);
        host.RunEventLoop(realm);
        Assert.Equal(["reset x-field"], host.Lines);
    }
}
