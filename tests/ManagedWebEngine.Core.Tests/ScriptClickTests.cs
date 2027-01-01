using ManagedWebEngine.Host;
using ManagedWebEngine.Script.IL;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// HTMLElement.click() (HTML 6.4.6, #1614) in both script engines on the real engine, as in Chrome: a synthetic (untrusted)
/// click with the activation behaviour of its activation target. A checkbox and a radio button change before the listeners
/// run and back when one cancels, input and change fire only for a connected one; a label clicks its control; a link is
/// followed, a submit button submits its form; a select, an option and a disabled control do nothing; a file input asks
/// for files only with transient activation.
/// </summary>
public sealed class ScriptClickTests
{
    private const string Html = """
        <button id="pick" style="position:fixed;left:0;top:0;width:100px;height:40px" onclick="document.getElementById('file').click()">Pick</button>
        <input id="cb" type="checkbox"><input id="radio" type="radio" name="g"><input id="other" type="radio" name="g" checked>
        <input id="off" type="checkbox" disabled><input id="blocked" type="checkbox"><input id="blockedRadio" type="radio" name="g">
        <label id="label" for="labeled">L</label><input id="labeled" type="checkbox">
        <a href="https://elsewhere.test/wrapped"><input id="inLink" type="checkbox"></a>
        <select id="select"><option>a</option><option id="option">b</option></select>
        <input id="file" type="file">
        <a id="link" href="https://elsewhere.test/go">go</a><a id="stay" href="https://elsewhere.test/stay">stay</a>
        <form id="f" action="https://elsewhere.test/submit"><input name="q" value="v"><button id="send" disabled>Disabled</button>
        <button id="submit">Go</button></form>
        <script>
          function run() {
            const $ = id => document.getElementById(id);
            const events = [];
            for (const id of ['cb', 'radio', 'off', 'blocked', 'blockedRadio', 'labeled', 'inLink', 'select']) {
              for (const type of ['click', 'input', 'change']) {
                $(id).addEventListener(type, e => events.push(id + ':' + type + ':' + e.isTrusted + ':' + $(id).checked));
              }
            }
            $('blocked').addEventListener('click', e => e.preventDefault());
            $('blockedRadio').addEventListener('click', e => e.preventDefault());
            $('stay').addEventListener('click', e => e.preventDefault());
            const loose = document.createElement('input');
            loose.type = 'checkbox';
            loose.addEventListener('change', () => events.push('loose:change'));
            for (const id of ['cb', 'radio', 'off', 'blocked', 'blockedRadio', 'label', 'inLink', 'select', 'option', 'file', 'link', 'stay', 'send', 'submit']) $(id).click();
            loose.click();
            events.push('after:' + ['radio', 'other', 'blocked', 'blockedRadio', 'inLink'].map(id => $(id).checked).join('/') + ':' + loose.checked);
            console.log('done:' + events.join(','));
          }
        </script>
        """;

    public static TheoryData<string> Engines => ["Jint", "IL"];

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Click_activates_like_chrome_toggling_before_the_listeners_and_following_links_and_submitting(string engine)
    {
        await using var session = engine == "Jint"
            ? await Session.OpenAsync(Html, scripts: true)
            : await Session.OpenAsync(Html, script: new ILScriptEngine());

        await session.SendAsync(new EvaluateScript(TextSelectionTests.Page, 1, "run()", false, false, null));
        var done = (await session.ReadUntilAsync<ConsoleMessage>(m => m.Text.StartsWith("done:", StringComparison.Ordinal)
            || m.Text.Contains("Error", StringComparison.Ordinal))).Text;
        await session.SyncAsync();

        Assert.Equal(string.Join(',',
            "done:cb:click:false:true", "cb:input:true:true", "cb:change:true:true",
            "radio:click:false:true", "radio:input:true:true", "radio:change:true:true",
            "blocked:click:false:true", "blockedRadio:click:false:true",
            "labeled:click:false:true", "labeled:input:true:true", "labeled:change:true:true",
            "inLink:click:false:true", "inLink:input:true:true", "inLink:change:true:true",
            "select:click:false:undefined", "select:click:false:undefined", "after:true/false/false/false/true:true"), done);
        Assert.Equal(["https://elsewhere.test/go"], session.Received.OfType<LinkClicked>().Select(m => m.Url));
        Assert.Equal(["https://elsewhere.test/submit?q=v"], session.Received.OfType<FormSubmitted>().Select(m => m.Url));
        Assert.Empty(session.Received.OfType<FilePickerRequested>());

        // From the click of a person the page has transient activation: the same click() asks the host for files.
        await session.ClickAsync(20, 20, 1000);
        Assert.Single((await session.SyncAsync()).OfType<FilePickerRequested>());
    }
}
