using ManagedWebEngine.Dom;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Contracts.Tests.Script;

/// <summary>
/// The part of the script engine contract both engines meet already (#1473): the tool values of CDP's Runtime domain
/// (<see cref="IScriptRealm.EvaluateValue"/>, <see cref="IScriptRealm.CallFunction"/>, <see cref="IScriptRealm.GetProperties"/>
/// and the handles) and the binding pattern's first interfaces, DOMException and EventTarget with Event. Jint runs it as part
/// of <see cref="ScriptEngineContract"/>, the own engine (Script.IL) on its own.
/// </summary>
public abstract class ScriptToolValueContract
{
    private const string ToolUrl = "https://example.test/page.html";

    protected abstract IScriptEngine CreateEngine();

    [Fact]
    public void Evaluate_value_returns_primitives_by_value_and_objects_as_handles_with_their_properties()
    {
        var (realm, _) = CreateToolRealm();

        Assert.Equal("3", realm.EvaluateValue("1 + 2", new ScriptValueOptions(ReturnByValue: true)).Settled().Value!.Json);
        Assert.Equal("\"ab\"", realm.EvaluateValue("'a' + 'b'", new ScriptValueOptions()).Settled().Value!.Json);
        Assert.Equal("{\"a\":1,\"b\":\"x\"}", realm.EvaluateValue("({a: 1, b: 'x'})", new ScriptValueOptions(ReturnByValue: true)).Settled().Value!.Json);
        Assert.Equal("undefined", realm.EvaluateValue("var declared = 4", new ScriptValueOptions()).Settled().Value!.Type);
        Assert.Equal("4", realm.EvaluateValue("declared", new ScriptValueOptions(ReturnByValue: true)).Settled().Value!.Json);

        var handle = realm.EvaluateValue("({a: 1, b: 'x'})", new ScriptValueOptions(ObjectGroup: "g")).Settled().Value!;
        Assert.Equal("object", handle.Type);
        Assert.Equal("Object", handle.ClassName);
        var properties = realm.GetProperties(handle.ObjectId!, true, null)!;
        Assert.Equal(["a=1", "b=\"x\""], properties.Select(p => $"{p.Name}={p.Value.Json}"));
        Assert.All(properties, p => Assert.True(p.IsOwn && p.Enumerable && p.Writable && p.Configurable));

        var array = realm.EvaluateValue("[1, 2, 3]", new ScriptValueOptions(ObjectGroup: "g")).Settled().Value!;
        Assert.Equal(("array", "Array(3)"), (array.Subtype, array.Description));
        Assert.Equal("function", realm.EvaluateValue("(function f() {})", new ScriptValueOptions()).Settled().Value!.Type);
    }

    [Fact]
    public void Objects_json_cannot_hold_come_back_by_value_as_an_empty_object()
    {
        var (realm, _) = CreateToolRealm();

        Assert.Equal(["{}", "{}", "{}"], new[] { "const o = {}; o.o = o; o", "({a: 1n})", "({toJSON() { throw new Error('no'); }})" }
            .Select(e => realm.EvaluateValue(e, new ScriptValueOptions(ReturnByValue: true)).Settled().Value!.Json));
        Assert.Equal("{}", realm.CallFunction("function () { const o = {}; o.o = o; return o; }", ScriptArgument.Undefined, [],
            new ScriptValueOptions(ReturnByValue: true)).Settled().Value!.Json);
    }

    [Fact]
    public void Getters_run_under_fresh_limits_and_what_they_throw_is_the_propertys_value()
    {
        var (realm, _) = CreateToolRealm();
        var handle = realm.EvaluateValue("""
            ({ get counted() { let i = 0; while (i < 100000) i++; return i; }, get failing() { throw new RangeError('no'); }, plain: 1 })
            """, new ScriptValueOptions(ObjectGroup: "g")).Settled().Value!;

        var properties = realm.GetProperties(handle.ObjectId!, true, null)!.ToDictionary(p => p.Name, p => p.Value);

        Assert.Equal("100000", properties["counted"].Json);
        Assert.Equal("error", properties["failing"].Subtype);
        Assert.Equal("1", properties["plain"].Json);
    }

    [Fact]
    public void A_page_that_may_not_compile_strings_still_answers_the_tools_but_its_own_eval_is_refused()
    {
        var (realm, host) = CreateToolRealm();
        host.CompilationRefusal = "Refused to evaluate a string as JavaScript because 'unsafe-eval' is not allowed.";

        Assert.Equal("3", realm.EvaluateValue("1 + 2", new ScriptValueOptions(ReturnByValue: true)).Settled().Value!.Json);
        Assert.Equal("4", realm.CallFunction("function (x) { return x * 2; }", ScriptArgument.Undefined, [new ScriptArgument(Json: "2")],
            new ScriptValueOptions(ReturnByValue: true)).Settled().Value!.Json);
        Assert.Equal("EvalError", realm.EvaluateValue("eval('1')", new ScriptValueOptions()).Settled().Exception!.Name);
    }

    [Fact]
    public void Values_json_cannot_hold_come_back_unserializable()
    {
        var (realm, _) = CreateToolRealm();

        Assert.Equal(["NaN", "-0", "Infinity", "10n"], new[] { "NaN", "-0", "1 / 0", "10n" }
            .Select(e => realm.EvaluateValue(e, new ScriptValueOptions(ReturnByValue: true)).Settled().Value!.Unserializable));
    }

    [Fact]
    public void A_thrown_exception_comes_back_with_its_name_and_the_thrown_value()
    {
        var (realm, _) = CreateToolRealm();

        var evaluation = realm.EvaluateValue("null.x", new ScriptValueOptions()).Settled();

        Assert.Null(evaluation.Value);
        Assert.Equal("TypeError", evaluation.Exception!.Name);
        Assert.Equal(("object", "error"), (evaluation.ExceptionValue!.Type, evaluation.ExceptionValue.Subtype));
        Assert.Equal("SyntaxError", realm.EvaluateValue("1 +", new ScriptValueOptions()).Settled().Exception!.Name);
    }

    [Fact]
    public void Call_function_passes_this_by_handle_and_arguments_by_value()
    {
        var (realm, _) = CreateToolRealm();
        var self = realm.EvaluateValue("({a: 1})", new ScriptValueOptions(ObjectGroup: "g")).Settled().Value!;

        var result = realm.CallFunction("function (x, y) { return this.a + x + y; }", new ScriptArgument(ObjectId: self.ObjectId),
            [new ScriptArgument(Json: "2"), new ScriptArgument(Unserializable: "Infinity")], new ScriptValueOptions(ReturnByValue: true)).Settled();
        var notAFunction = realm.CallFunction("42", ScriptArgument.Undefined, [], new ScriptValueOptions()).Settled();

        Assert.Equal("Infinity", result.Value!.Unserializable);
        Assert.Equal("TypeError", notAFunction.Exception!.Name);
    }

    [Fact]
    public void Released_handles_and_groups_are_gone()
    {
        var (realm, _) = CreateToolRealm();
        var first = realm.EvaluateValue("({})", new ScriptValueOptions(ObjectGroup: "one")).Settled().Value!.ObjectId!;
        var second = realm.EvaluateValue("({})", new ScriptValueOptions(ObjectGroup: "two")).Settled().Value!.ObjectId!;
        var third = realm.EvaluateValue("({})", new ScriptValueOptions(ObjectGroup: "two")).Settled().Value!.ObjectId!;

        realm.ReleaseObject(first);
        realm.ReleaseObjectGroup("two");

        Assert.Null(realm.GetProperties(first, true, null));
        Assert.Null(realm.GetProperties(second, true, null));
        Assert.Null(realm.GetProperties(third, true, null));
        Assert.Null(realm.GetProperties("unknown", true, null));
    }

    [Fact]
    public void An_awaited_promise_settles_the_evaluation_when_its_reactions_run()
    {
        var (realm, host) = CreateToolRealm();

        var fulfilled = realm.EvaluateValue("Promise.resolve(5)", new ScriptValueOptions(ReturnByValue: true, AwaitPromise: true));
        var rejected = realm.EvaluateValue("Promise.reject(new RangeError('no'))", new ScriptValueOptions(AwaitPromise: true));
        RunMicrotasks(realm, host);

        Assert.Equal("5", fulfilled.Settled().Value!.Json);
        Assert.Equal("RangeError", rejected.Settled().Exception!.Name);
        Assert.StartsWith("Uncaught (in promise) RangeError: no", rejected.Settled().Exception!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dom_exception_has_its_name_message_legacy_code_and_constants_and_is_an_error()
    {
        var (realm, _) = CreateToolRealm(NewDocument());

        var values = realm.EvaluateValue("""
            const e = new DOMException('gone', 'NotFoundError');
            const plain = new DOMException();
            [e.name, e.message, e.code, e instanceof Error, e instanceof DOMException, DOMException.NOT_FOUND_ERR,
             e.INVALID_STATE_ERR, plain.name, plain.message, plain.code, new DOMException('x', 'Other').code,
             new DOMException('', 'InUseAttributeError').code,
             Object.getPrototypeOf(DOMException.prototype) === Error.prototype]
            """, new ScriptValueOptions(ReturnByValue: true)).Settled();

        Assert.Equal("[\"NotFoundError\",\"gone\",8,true,true,8,11,\"Error\",\"\",0,0,10,true]", values.Value!.Json);
    }

    [Fact]
    public void Event_target_dispatches_to_functions_and_handle_event_objects_in_order_once_and_cancelable()
    {
        var (realm, _) = CreateToolRealm(NewDocument());

        var values = realm.EvaluateValue("""
            const log = [];
            const target = new EventTarget();
            const listener = e => log.push('f:' + e.type + ':' + e.eventPhase);
            target.addEventListener('ping', listener);
            target.addEventListener('ping', listener);
            target.addEventListener('ping', { handleEvent(e) { log.push('o:' + (this !== target)); e.preventDefault(); } });
            target.addEventListener('ping', () => log.push('once'), { once: true });
            const event = new Event('ping', { cancelable: true });
            const first = target.dispatchEvent(event);
            const second = target.dispatchEvent(new Event('ping'));
            target.removeEventListener('ping', listener);
            target.dispatchEvent(new Event('ping'));
            [log.join(' '), first, second, event.defaultPrevented, event.isTrusted, event.eventPhase, Event.AT_TARGET,
             event instanceof Event, typeof event.timeStamp]
            """, new ScriptValueOptions(ReturnByValue: true)).Settled();

        Assert.Null(values.Exception);
        Assert.Equal("[\"f:ping:2 o:true once f:ping:2 o:true o:true\",false,true,true,false,0,2,true,\"number\"]",
            values.Value!.Json);
    }

    [Fact]
    public void Event_target_bindings_check_their_arguments_and_turn_dom_errors_into_dom_exceptions()
    {
        var (realm, _) = CreateToolRealm(NewDocument());

        var values = realm.EvaluateValue("""
            const name = f => { try { f(); return 'none'; } catch (e) { return e.name + (e instanceof DOMException ? ':dom' : ''); } };
            const target = new EventTarget();
            const event = new Event('x');
            let nested = 'not run';
            target.addEventListener('x', () => { nested = name(() => target.dispatchEvent(event)); });
            target.dispatchEvent(event);
            [name(() => target.dispatchEvent({})), name(() => Event('x')),
             name(() => new Event()), name(() => EventTarget.prototype.addEventListener.call({}, 'x', null)), nested,
             name(() => target.addEventListener('x', null))]
            """, new ScriptValueOptions(ReturnByValue: true)).Settled();

        Assert.Equal("[\"TypeError\",\"TypeError\",\"TypeError\",\"TypeError\",\"InvalidStateError:dom\",\"none\"]",
            values.Value!.Json);
    }

    [Fact]
    public void A_throwing_listener_is_reported_and_the_dispatch_goes_on()
    {
        var (realm, host) = CreateToolRealm(NewDocument());

        var values = realm.EvaluateValue("""
            const log = [];
            const target = new EventTarget();
            target.addEventListener('x', () => { throw new TypeError('listener failed'); });
            target.addEventListener('x', () => log.push('second'));
            const result = target.dispatchEvent(new Event('x'));
            [log.join(), result]
            """, new ScriptValueOptions(ReturnByValue: true)).Settled();

        Assert.Equal("[\"second\",true]", values.Value!.Json);
        Assert.Contains(host.Console, line => line.Contains("listener failed", StringComparison.Ordinal));
    }

    private protected (IScriptRealm Realm, ScriptEngineContract.RecordingHost Host) CreateToolRealm(Document? document = null)
    {
        var host = new ScriptEngineContract.RecordingHost();
        return (CreateEngine().CreateRealm(new ScriptRealmOptions(ToolUrl, host) { Document = document }), host);
    }

    private protected static Document NewDocument() =>
        new(Primitives.Url.TryParse(ToolUrl, null, out var url) ? url! : throw new InvalidOperationException());

    private static void RunMicrotasks(IScriptRealm realm, ScriptEngineContract.RecordingHost host)
    {
        for (var i = 0; i < host.Microtasks.Count; i++)
        {
            Assert.True(realm.Invoke(host.Microtasks[i]).Succeeded);
        }
    }
}

public sealed class ILScriptToolValueContract : ScriptToolValueContract
{
    protected override IScriptEngine CreateEngine() => new ManagedWebEngine.Script.IL.ILScriptEngine();

    // Where the own engine follows Chrome and Jint's bindings do not yet (Jint's behaviour stays as it is, #1473): one wrapper
    // per target, so event.target is the constructed EventTarget, and the argument count check of addEventListener.
    [Fact]
    public void The_wrapper_of_a_target_is_the_same_object_and_a_missing_listener_argument_is_a_type_error()
    {
        var (realm, _) = CreateToolRealm(NewDocument());

        var values = realm.EvaluateValue("""
            class Custom extends EventTarget {}
            const target = new Custom();
            let seen;
            target.addEventListener('x', e => { seen = [e.target === target, e.currentTarget === target, e.composedPath()[0] === target]; });
            target.dispatchEvent(new Event('x'));
            let error = 'none';
            try { target.addEventListener('x'); } catch (e) { error = e.name; }
            [...seen, target instanceof EventTarget, error]
            """, new ScriptValueOptions(ReturnByValue: true)).Settled();

        Assert.Equal("[true,true,true,true,\"TypeError\"]", values.Value!.Json);
    }
}
