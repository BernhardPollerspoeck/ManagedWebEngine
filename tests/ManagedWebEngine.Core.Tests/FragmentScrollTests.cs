using Session = ManagedWebEngine.Core.Tests.TextSelectionTests.Session;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// HTML "scroll to the fragment" when a document loads (#1332): the viewport starts at the element the URL's fragment names,
/// as Acid2 needs for <c>test.html#top</c>.
/// </summary>
public sealed class FragmentScrollTests
{
    private const string Page = """
        <style>html{background:rgb(255,255,255)}body{margin:0}#spacer{height:1000px;background:rgb(255,0,0)}
        #target{height:400px;background:rgb(0,0,255)}</style><div id="spacer"></div><div id="target"></div>
        """;

    [Fact]
    public async Task A_loaded_document_starts_scrolled_to_the_element_its_fragment_names()
    {
        await using var session = await Session.OpenAsync(string.Empty, url: "data:text/html," + Uri.EscapeDataString(Page) + "#target");

        var pixels = await session.FramePixelsAsync();

        // BGRA8: the top left pixel is the blue target, not the red spacer above it.
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, pixels[..4]);
    }

    [Fact]
    public async Task A_fragment_that_names_no_element_leaves_the_document_at_the_top()
    {
        await using var session = await Session.OpenAsync(string.Empty, url: "data:text/html," + Uri.EscapeDataString(Page) + "#missing");

        var pixels = await session.FramePixelsAsync();

        Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixels[..4]);
    }
}
