using ManagedWebEngine.Text;

namespace ManagedWebEngine.TestDoubles;

/// <summary>
/// A line breaker that allows a break after every run of spaces and forces one after a line feed.
/// Not UAX #14: for tests of code that consumes <see cref="ILineBreaker"/>.
/// </summary>
public sealed class SpaceLineBreaker : ILineBreaker
{
    public void FindBreakOpportunities(ReadOnlySpan<char> text, string? language, Span<LineBreakKind> result)
    {
        if (result.Length < text.Length)
        {
            throw new ArgumentException("The result span is shorter than the text.", nameof(result));
        }

        for (var i = 0; i < text.Length; i++)
        {
            result[i] = i == 0 ? LineBreakKind.None
                : text[i - 1] == '\n' ? LineBreakKind.Mandatory
                : text[i - 1] == ' ' && text[i] != ' ' ? LineBreakKind.Allowed
                : LineBreakKind.None;
        }
    }
}
