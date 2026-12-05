namespace ManagedWebEngine.Accessibility.Tests;

/// <summary>Implicit roles of HTML-AAM and explicit ARIA roles; null means the element is no node of its own.</summary>
public sealed class RoleMappingTests
{
    [Theory]
    [InlineData("<a id=t href=x>a</a>", "link")]
    [InlineData("<a id=t>a</a>", null)]
    [InlineData("<button id=t>b</button>", "button")]
    [InlineData("<svg id=t><circle r=1 /></svg>", "img")]
    [InlineData("<svg><g id=t></g></svg>", null)]
    [InlineData("<h3 id=t>h</h3>", "heading")]
    [InlineData("<input id=t type=checkbox>", "checkbox")]
    [InlineData("<input id=t type=radio>", "radio")]
    [InlineData("<input id=t type=range>", "slider")]
    [InlineData("<input id=t type=number>", "spinbutton")]
    [InlineData("<input id=t>", "textbox")]
    [InlineData("<input id=t type=email>", "textbox")]
    [InlineData("<input id=t type=search>", "searchbox")]
    [InlineData("<input id=t list=l>", "combobox")]
    [InlineData("<input id=t type=submit>", "button")]
    [InlineData("<select id=t><option>a</option></select>", "combobox")]
    [InlineData("<select id=t multiple><option>a</option></select>", "listbox")]
    [InlineData("<select id=t size=3><option>a</option></select>", "listbox")]
    [InlineData("<select><option id=t>a</option></select>", "option")]
    [InlineData("<textarea id=t></textarea>", "textbox")]
    [InlineData("<ul id=t><li>a</li></ul>", "list")]
    [InlineData("<ol><li id=t>a</li></ol>", "listitem")]
    [InlineData("<nav id=t></nav>", "navigation")]
    [InlineData("<main id=t></main>", "main")]
    [InlineData("<header id=t></header>", "banner")]
    [InlineData("<article><header id=t></header></article>", null)]
    [InlineData("<footer id=t></footer>", "contentinfo")]
    [InlineData("<aside id=t></aside>", "complementary")]
    [InlineData("<section id=t></section>", null)]
    [InlineData("<section id=t aria-label=News></section>", "region")]
    [InlineData("<form id=t></form>", "form")]
    [InlineData("<fieldset id=t></fieldset>", "group")]
    [InlineData("<img id=t src=a.png alt=Logo>", "img")]
    [InlineData("<img id=t src=a.png alt=\"\">", null)]
    [InlineData("<hr id=t>", "separator")]
    [InlineData("<p id=t>p</p>", "paragraph")]
    [InlineData("<progress id=t></progress>", "progressbar")]
    [InlineData("<dialog id=t open></dialog>", "dialog")]
    [InlineData("<table id=t><tr><td>a</td></tr></table>", "table")]
    [InlineData("<table><tr id=t><td>a</td></tr></table>", "row")]
    [InlineData("<table><tr><td id=t>a</td></tr></table>", "cell")]
    [InlineData("<table><tr><th id=t>a</th></tr></table>", "columnheader")]
    [InlineData("<table><tr><th id=t scope=row>a</th></tr></table>", "rowheader")]
    [InlineData("<div id=t>d</div>", null)]
    [InlineData("<div id=t tabindex=0>d</div>", "generic")]
    public void Html_elements_map_to_their_html_aam_role(string html, string? role) =>
        Assert.Equal(role, Fixture.Builder().RoleOf(Fixture.Target(html)));

    [Theory]
    [InlineData("<div id=t role=button>b</div>", "button")]
    [InlineData("<div id=t role=\"foo BUTTON link\">b</div>", "button")]
    [InlineData("<div id=t role=widget>abstract roles are not valid</div>", null)]
    [InlineData("<span id=t role=image></span>", "img")]
    [InlineData("<h1 id=t role=presentation>h</h1>", null)]
    [InlineData("<ul id=t role=none><li>a</li></ul>", null)]
    [InlineData("<button id=t role=none>focusable elements keep their role</button>", "button")]
    [InlineData("<a id=t href=x role=button>a</a>", "button")]
    public void An_explicit_role_wins_where_allowed(string html, string? role) =>
        Assert.Equal(role, Fixture.Builder().RoleOf(Fixture.Target(html)));

    [Theory]
    [InlineData("<h1 id=t>h</h1>", 1)]
    [InlineData("<h6 id=t>h</h6>", 6)]
    [InlineData("<h2 id=t aria-level=5>h</h2>", 5)]
    [InlineData("<div id=t role=heading>h</div>", 2)]
    [InlineData("<div id=t role=heading aria-level=4>h</div>", 4)]
    [InlineData("<p id=t>p</p>", 0)]
    public void Headings_have_a_level(string html, int level)
    {
        var element = Fixture.Target(html);

        Assert.Equal(level, AccessibleRoles.Level(element, AccessibleRoles.Of(element, focusable: false)));
    }
}
