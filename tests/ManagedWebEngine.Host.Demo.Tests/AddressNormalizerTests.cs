namespace ManagedWebEngine.Host.Demo.Tests;

public sealed class AddressNormalizerTests
{
    [Theory]
    [InlineData("example.com", "https://example.com")]
    [InlineData("  info.cern.ch/hypertext  ", "https://info.cern.ch/hypertext")]
    [InlineData("localhost:8080/page", "https://localhost:8080/page")]
    [InlineData("http://info.cern.ch/", "http://info.cern.ch/")]
    [InlineData("https://example.com/a?b=c#d", "https://example.com/a?b=c#d")]
    [InlineData("HTTPS://EXAMPLE.COM", "HTTPS://EXAMPLE.COM")]
    [InlineData("about:blank", "about:blank")]
    [InlineData("data:text/html,<p>hi", "data:text/html,<p>hi")]
    [InlineData("file:///tmp/page.html", "file:///tmp/page.html")]
    public void Missing_scheme_becomes_https_and_urls_stay(string input, string expected) =>
        Assert.Equal(expected, AddressNormalizer.Normalize(input));

    [Theory]
    [InlineData("C:\\pages\\index.html", "file:///C:/pages/index.html")]
    [InlineData("D:/my pages/a.html", "file:///D:/my%20pages/a.html")]
    [InlineData("\\\\server\\share\\a.html", "file://server/share/a.html")]
    public void Windows_paths_become_file_urls(string input, string expected) =>
        Assert.Equal(expected, AddressNormalizer.Normalize(input));

    [Fact]
    public void Absolute_and_relative_local_paths_become_file_urls()
    {
        var file = Path.Combine(Path.GetTempPath(), $"mwe-demo-{Guid.NewGuid():N}.html");
        File.WriteAllText(file, "<p>x</p>");
        try
        {
            var expected = new Uri(file).AbsoluteUri;
            Assert.Equal(expected, AddressNormalizer.Normalize(file));

            var relative = Path.GetRelativePath(Environment.CurrentDirectory, file);
            Assert.Equal(expected, AddressNormalizer.Normalize(relative));
            Assert.StartsWith("file:///", AddressNormalizer.Normalize("./page.html"));
            Assert.StartsWith("file:///", AddressNormalizer.Normalize("../page.html"));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Empty_input_is_nothing_to_navigate_to(string? input) => Assert.Null(AddressNormalizer.Normalize(input));
}
