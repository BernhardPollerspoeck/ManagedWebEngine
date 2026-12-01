namespace ManagedWebEngine.Host.Avalonia.Tests;

public sealed class NavigationHistoryTests
{
    [Fact]
    public void Back_and_forward_walk_the_entries()
    {
        var history = new NavigationHistory();
        history.Push("https://a.test/");
        history.Push("https://b.test/");
        history.Push("https://c.test/");

        Assert.True(history.CanGoBack);
        Assert.False(history.CanGoForward);
        Assert.Equal("https://b.test/", history.GoBack());
        Assert.Equal("https://a.test/", history.GoBack());
        Assert.False(history.CanGoBack);
        Assert.Null(history.GoBack());
        Assert.Equal("https://b.test/", history.GoForward());
        Assert.Equal("https://b.test/", history.Current);
        Assert.True(history.CanGoForward);
    }

    [Fact]
    public void A_new_navigation_drops_the_forward_entries()
    {
        var history = new NavigationHistory();
        history.Push("https://a.test/");
        history.Push("https://b.test/");
        history.GoBack();

        history.Push("https://c.test/");

        Assert.Equal(["https://a.test/", "https://c.test/"], history.Entries);
        Assert.False(history.CanGoForward);
    }

    [Fact]
    public void The_same_url_twice_in_a_row_is_one_entry_and_redirects_replace_the_current_one()
    {
        var history = new NavigationHistory();
        history.Push("http://a.test/");
        history.Push("http://a.test/");
        history.ReplaceCurrent("https://a.test/");

        Assert.Equal(["https://a.test/"], history.Entries);
        Assert.False(history.CanGoBack);
    }
}
