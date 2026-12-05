namespace ManagedWebEngine.Accessibility.Tests;

/// <summary>
/// Accessible name and description (accname 1.2). The first fixtures are the examples of the specification (steps 2A to
/// 2I), the others the HTML-AAM rules for the host language.
/// </summary>
public sealed class AccessibleNameTests
{
    public static TheoryData<string, string> SpecExamples() => new()
    {
        // 2B: element2 refers to element1, which refers to element3; the reference of element1 is not followed again, and
        // element1 has no content of its own.
        { """<div id="el1" role="button" aria-labelledby="el3"></div><div id="t" role="button" aria-labelledby="el1"></div><div id="el3"> hello </div>""", "" },
        { """<div id="t" role="button" aria-labelledby="el3"></div><div id="el3"> hello </div>""", "hello" },
        // 2B: several ids, the element itself among them.
        { """<button id="t" aria-labelledby="t file">Delete</button><span id="file">report.pdf</span>""", "Delete report.pdf" },
        // 2B before 2D: aria-labelledby wins over aria-label.
        { """<button id="t" aria-label="Close" aria-labelledby="lbl">X</button><span id="lbl">Dismiss dialog</span>""", "Dismiss dialog" },
        // 2A: hidden content referenced by aria-labelledby is used.
        { """<button id="t" aria-labelledby="h">X</button><span id="h" hidden>Hidden label</span>""", "Hidden label" },
        // 2A: hidden content of the element itself is not.
        { """<a id="t" href="#">Visible <span aria-hidden="true">secret </span>text</a>""", "Visible text" },
        // 2C: a control embedded in the label adds its value ("Flash the screen 5 times.").
        { """<label for="t"><input type="checkbox" id="t"> Flash the screen <span tabindex="0" role="textbox" aria-label="number of times">5</span> times.</label>""", "Flash the screen 5 times." },
        // 2C: an embedded select adds its selected option.
        { """<input type="checkbox" id="t" aria-labelledby="a s b"><span id="a">Show</span><select id="s"><option>10</option><option selected>25</option></select><span id="b">rows</span>""", "Show 25 rows" },
        // 2C: an embedded text field adds its value.
        { """<label>Wait <input type="text" value="3"> seconds <input id="t" type="checkbox"></label>""", "Wait 3 seconds" },
        // 2D: aria-label wins over the content.
        { """<button id="t" aria-label="Close">X</button>""", "Close" },
        // 2F: name from content, also of nested elements.
        { """<h2 id="t">Hello <em>big</em> world</h2>""", "Hello big world" },
        // 2F: roles without name from content get none from it.
        { """<nav id="t">Main links</nav>""", "" },
        // 2I: the title attribute is the last resort.
        { """<a id="t" href="/" title="Home"><img src="home.png" alt=""></a>""", "Home" },
        // Roles that cannot be named have no name.
        { """<p id="t" aria-label="Paragraph">text</p>""", "" },
    };

    public static TheoryData<string, string> HostLanguageRules() => new()
    {
        // Inline SVG (#1267): the first <title> child, after aria-label.
        { """<svg id="t" viewBox="0 0 16 16"><title> Mail  icon </title><path d="M0 0h1"/></svg>""", "Mail icon" },
        { """<svg id="t" aria-label="Home"><title>Ignored</title></svg>""", "Home" },
        { """<svg id="t"><g><title>Nested</title></g></svg>""", "" },
        { """<label for="t">User name</label><input id="t">""", "User name" },
        { """<label>Email <input id="t" type="email"></label>""", "Email" },
        { """<label for="t">First</label><label for="t">second</label><input id="t">""", "First second" },
        { """<input id="t" title="Search the site" placeholder="Search">""", "Search the site" },
        { """<input id="t" placeholder="Search">""", "Search" },
        { """<input id="t" type="submit">""", "Submit" },
        { """<input id="t" type="reset">""", "Reset" },
        { """<input id="t" type="button" value="Go">""", "Go" },
        { """<input id="t" type="image" alt="Send">""", "Send" },
        { """<img id="t" src="a.png" alt="Company logo">""", "Company logo" },
        { """<img id="t" src="a.png" title="Logo">""", "Logo" },
        { """<fieldset id="t"><legend>Shipping</legend><input></fieldset>""", "Shipping" },
        { """<table id="t"><caption>Prices</caption><tr><td>1</td></tr></table>""", "Prices" },
        { """<figure id="t"><img src="a.png" alt="x"><figcaption>A chart</figcaption></figure>""", "A chart" },
        { """<label for="t">Size</label><select id="t"><option>S</option></select>""", "Size" },
        { """<a id="t" href="/"><img src="a.png" alt="Start page"></a>""", "Start page" },
        { "<button id=\"t\">  Save\n   changes </button>", "Save changes" },
    };

    [Theory]
    [MemberData(nameof(SpecExamples))]
    public void Accname_spec_examples(string html, string name) => Assert.Equal(name, NameOf(html));

    [Theory]
    [MemberData(nameof(HostLanguageRules))]
    public void Html_aam_name_rules(string html, string name) => Assert.Equal(name, NameOf(html));

    [Fact]
    public void Description_comes_from_aria_describedby_with_hidden_references()
    {
        var element = Fixture.Target("""<button id="t" aria-describedby="d1 d2">Save</button><span id="d1">Saves</span><span id="d2" hidden>the file</span>""");

        Assert.Equal("Saves the file", AccessibleNames.Description(element, AccessibleNames.Name(element, "button")));
    }

    [Theory]
    [InlineData("""<button id="t" title="Saves the file">Save</button>""", "Save", "Saves the file")]
    [InlineData("""<button id="t" aria-description="Opens a dialog">Open</button>""", "Open", "Opens a dialog")]
    [InlineData("""<img id="t" src="a.png" title="Logo">""", "Logo", "")]
    public void Description_is_aria_description_or_a_title_that_is_not_the_name(string html, string name, string description)
    {
        var element = Fixture.Target(html);
        var role = AccessibleRoles.Of(element, Fixture.IsFocusable(element));

        Assert.Equal(name, AccessibleNames.Name(element, role));
        Assert.Equal(description, AccessibleNames.Description(element, name));
    }

    [Theory]
    [InlineData("""<input id="t" value="Ada">""", "Ada")]
    [InlineData("""<input id="t" type="password" value="abc">""", "•••")]
    [InlineData("""<textarea id="t">Some text</textarea>""", "Some text")]
    [InlineData("""<select id="t"><option>A</option><option selected>B</option></select>""", "B")]
    [InlineData("""<input id="t" type="range" value="7">""", "7")]
    [InlineData("""<div id="t" role="slider" aria-valuenow="3" aria-valuetext="three"></div>""", "three")]
    [InlineData("""<button id="t">b</button>""", "")]
    public void Controls_have_their_value(string html, string value)
    {
        var element = Fixture.Target(html);

        Assert.Equal(value, AccessibleNames.Value(element, AccessibleRoles.Of(element, Fixture.IsFocusable(element))));
    }

    [Theory]
    [InlineData("""<input id="t" value="Ada">""", "Grace")]
    [InlineData("""<input id="t" type="password" value="abc">""", "•••••")]
    [InlineData("""<textarea id="t">Some text</textarea>""", "Grace")]
    public void Text_controls_have_their_current_value(string html, string value)
    {
        var element = Fixture.Target(html);
        element.GetOrCreateFormState(string.Empty).SetValue("Grace", 5);

        Assert.Equal(value, AccessibleNames.Value(element, AccessibleRoles.Of(element, Fixture.IsFocusable(element))));
    }

    private static string NameOf(string html)
    {
        var element = Fixture.Target(html);
        return AccessibleNames.Name(element, AccessibleRoles.Of(element, Fixture.IsFocusable(element)));
    }
}
