using ManagedWebEngine.Host;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.IL;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// HTMLElement.click() (HTML 6.4.6, #1614) in both script engines on the real engine: a synthetic (untrusted) click, and
/// after it the activation behaviour the mouse has: a checkbox and a radio button toggle and fire input and change, a link
/// is followed, a submit button submits its form; a canceled click and a disabled control do nothing.
/// </summary>
public sealed class ScriptClickTests
{
    private const string Html = """
        <input id="cb" type="checkbox"><input id="radio" type="radio" name="g"><input id="off" type="checkbox" disabled>
        <input id="blocked" type="checkbox">
        <a id="link" href="https://elsewhere.test/go">go</a><a id="stay" href="https://elsewhere.test/stay">stay</a>
        <form id="f" action="https://elsewhere.test/submit"><input name="q" value="v"><button id="send" disabled>Disabled</button>
        <button id="submit">Go</button></form>
        <script>
          function run() {
            const events = [];
            for (const id of ['cb', 'radio', 'off', 'blocked']) {
              const control = document.getElementById(id);
              for (const type of ['click', 'input', 'change']) {
                control.addEventListener(type, e => events.push(id + ':' + type + ':' + e.isTrusted + ':' + control.checked));
              }
            }
            document.getElementById('blocked').addEventListener('click', e => e.preventDefault());
            document.getElementById('stay').addEventListener('click', e => e.preventDefault());
            for (const id of ['cb', 'radio', 'off', 'blocked', 'link', 'stay', 'send', 'submit']) document.getElementById(id).click();
            console.log('done:' + events.join(','));
          }
        </script>
        """;

    public static TheoryData<string> Engines => ["Jint", "IL"];

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Click_toggles_checkbox_and_radio_follows_links_and_submits_unless_canceled_or_disabled(string engine)
    {
        await using var session = engine == "Jint"
            ? await Session.OpenAsync(Html, scripts: true)
            : await Session.OpenAsync(Html, script: new ILScriptEngine());

        await session.SendAsync(new EvaluateScript(TextSelectionTests.Page, 1, "run()", false, false, null));
        var done = (await session.ReadUntilAsync<ConsoleMessage>(m => m.Text.StartsWith("done:", StringComparison.Ordinal)
            || m.Text.Contains("Error", StringComparison.Ordinal))).Text;
        await session.SyncAsync();

        // The click of the script is untrusted, input and change of the activation are not. As with the mouse, the checkedness
        // changes after the click's dispatch (not before it, as in a browser's legacy-pre-activation); a canceled click toggles nothing.
        Assert.Equal(
            "done:cb:click:false:false,cb:input:true:true,cb:change:true:true,radio:click:false:false,radio:input:true:true,radio:change:true:true,blocked:click:false:false",
            done);
        Assert.Equal(["https://elsewhere.test/go"], session.Received.OfType<LinkClicked>().Select(m => m.Url));
        Assert.Equal(["https://elsewhere.test/submit?q=v"], session.Received.OfType<FormSubmitted>().Select(m => m.Url));
    }
}
