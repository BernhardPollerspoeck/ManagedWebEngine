using ManagedWebEngine.Text;

namespace ManagedWebEngine.Contracts.Tests.Text;

/// <summary>
/// The contract of <see cref="ILineBreaker"/>. The pattern every contract follows: an abstract class with all tests,
/// and one small derived class per implementation that only creates it. xUnit runs the inherited tests for every
/// derived class, so each implementation runs the same suite and the report shows the results per implementation.
/// </summary>
public abstract class LineBreakerContract
{
    protected abstract ILineBreaker CreateLineBreaker();

    [Fact]
    public void No_break_before_the_first_character()
    {
        var result = FindBreaks("hello world");

        Assert.Equal(LineBreakKind.None, result[0]);
    }

    [Fact]
    public void Break_allowed_after_a_space_between_words()
    {
        var result = FindBreaks("hello world");

        Assert.Equal(LineBreakKind.Allowed, result[6]);
        Assert.All(result[1..6], kind => Assert.Equal(LineBreakKind.None, kind));
    }

    [Fact]
    public void Break_mandatory_after_a_line_feed()
    {
        var result = FindBreaks("a\nb");

        Assert.Equal(LineBreakKind.Mandatory, result[2]);
    }

    [Fact]
    public void Empty_text_writes_nothing()
    {
        Span<LineBreakKind> result = [];

        CreateLineBreaker().FindBreakOpportunities([], null, result);
    }

    private LineBreakKind[] FindBreaks(string text)
    {
        var result = new LineBreakKind[text.Length];
        CreateLineBreaker().FindBreakOpportunities(text, "en", result);
        return result;
    }
}

/// <summary>Proves the pattern with the shared test double; real implementations add their own derived class.</summary>
public sealed class SpaceLineBreakerContract : LineBreakerContract
{
    protected override ILineBreaker CreateLineBreaker() => new TestDoubles.SpaceLineBreaker();
}

public sealed class UnicodeLineBreakerContract : LineBreakerContract
{
    protected override ILineBreaker CreateLineBreaker() => new ManagedWebEngine.Text.Unicode.UnicodeLineBreaker();
}
