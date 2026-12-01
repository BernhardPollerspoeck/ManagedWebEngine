using ManagedWebEngine.Text;

namespace ManagedWebEngine.Contracts.Tests.Text;

/// <summary>The contract of <see cref="IBidiResolver"/> (see <see cref="LineBreakerContract"/> for the pattern).</summary>
public abstract class BidiResolverContract
{
    protected abstract IBidiResolver CreateResolver();

    [Fact]
    public void Left_to_right_text_stays_at_level_zero()
    {
        var (paragraph, levels) = Resolve("hello world", TextDirection.Ltr);

        Assert.Equal(0, paragraph);
        Assert.All(levels, level => Assert.Equal(0, level));
    }

    [Fact]
    public void Hebrew_in_a_left_to_right_paragraph_gets_level_one()
    {
        var (_, levels) = Resolve("ab אב cd", TextDirection.Ltr);

        Assert.Equal([0, 0, 0, 1, 1, 0, 0, 0], levels);
    }

    [Fact]
    public void Numbers_in_a_right_to_left_paragraph_get_level_two()
    {
        var (paragraph, levels) = Resolve("א 12", TextDirection.Rtl);

        Assert.Equal(1, paragraph);
        Assert.Equal([1, 1, 2, 2], levels);
    }

    [Fact]
    public void Without_a_direction_the_first_strong_character_decides()
    {
        Assert.Equal(1, Resolve("123 א abc", null).Paragraph);
        Assert.Equal(0, Resolve("123 abc א", null).Paragraph);
        Assert.Equal(0, Resolve("123", null).Paragraph);
    }

    [Fact]
    public void Both_units_of_a_surrogate_pair_get_the_same_level()
    {
        // U+10900 PHOENICIAN LETTER ALF is right-to-left.
        var (_, levels) = Resolve("a\U00010900", TextDirection.Ltr);

        Assert.Equal([0, 1, 1], levels);
    }

    [Fact]
    public void An_override_forces_the_direction()
    {
        var (_, levels) = Resolve("‮abc‬", TextDirection.Ltr);

        Assert.Equal([1, 1, 1], levels[1..4]);
    }

    [Fact]
    public void Empty_text_writes_nothing()
    {
        Span<byte> levels = [];

        Assert.Equal(1, CreateResolver().ResolveLevels([], TextDirection.Rtl, levels));
    }

    [Fact]
    public void L2_reverses_the_right_to_left_runs()
    {
        Assert.Equal([0, 1, 4, 3, 2, 5], BidiReordering.VisualOrder([0, 0, 1, 1, 1, 0]));
        Assert.Equal([3, 2, 0, 1], BidiReordering.VisualOrder([2, 2, 1, 1]));
    }

    private (byte Paragraph, byte[] Levels) Resolve(string text, TextDirection? direction)
    {
        var levels = new byte[text.Length];
        var paragraph = CreateResolver().ResolveLevels(text, direction, levels);
        return (paragraph, levels);
    }
}

public sealed class UnicodeBidiResolverContract : BidiResolverContract
{
    protected override IBidiResolver CreateResolver() => new ManagedWebEngine.Text.Unicode.UnicodeBidiResolver();
}
