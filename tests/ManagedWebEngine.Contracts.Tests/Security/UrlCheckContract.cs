using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.UrlCheck;

namespace ManagedWebEngine.Contracts.Tests.Security;

/// <summary>
/// The contract of <see cref="IUrlCheck"/> (#1194): a defined verdict for every http and https URL, cancellation honoured,
/// several checks at once. The repository has no implementation (a host brings its own, e.g. Safe Browsing); the test
/// double runs the suite here, and an implementation proves itself with a derived class in its own tests.
/// </summary>
public abstract class UrlCheckContract
{
    /// <summary>A check that flags <paramref name="url"/> with <paramref name="verdict"/>.</summary>
    protected abstract IUrlCheck CreateFlagging(string url, UrlVerdict verdict);

    [Theory]
    [InlineData("https://example.test/")]
    [InlineData("http://example.test/path?query=1#fragment")]
    [InlineData("https://xn--bcher-kva.test/b%C3%BCcher")]
    public async Task Answers_a_defined_verdict_for_an_http_or_https_url(string url)
    {
        var check = CreateFlagging("https://flagged.test/", UrlVerdict.Phishing);

        var verdict = await check.CheckAsync(url, TestContext.Current.CancellationToken);

        Assert.True(Enum.IsDefined(verdict), verdict.ToString());
    }

    [Theory]
    [InlineData(UrlVerdict.Malware)]
    [InlineData(UrlVerdict.Phishing)]
    [InlineData(UrlVerdict.UnwantedSoftware)]
    public async Task Answers_the_threat_of_a_flagged_url(UrlVerdict threat)
    {
        var check = CreateFlagging("https://flagged.test/download", threat);

        Assert.Equal(threat, await check.CheckAsync("https://flagged.test/download", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_cancelled_check_throws_OperationCanceledException()
    {
        var check = CreateFlagging("https://flagged.test/", UrlVerdict.Malware);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.CheckAsync("https://flagged.test/", cancelled.Token).AsTask());
    }

    [Fact]
    public async Task Answers_several_checks_at_once()
    {
        var check = CreateFlagging("https://flagged.test/7", UrlVerdict.Malware);

        var verdicts = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(i => check.CheckAsync($"https://flagged.test/{i}", TestContext.Current.CancellationToken).AsTask()));

        Assert.Equal(UrlVerdict.Malware, verdicts[7]);
        Assert.All(verdicts, verdict => Assert.True(Enum.IsDefined(verdict)));
    }
}

/// <summary>The test double runs the contract; its own behaviour (Unknown, recording, hanging) is checked below.</summary>
public sealed class ScriptedUrlCheckContract : UrlCheckContract
{
    protected override IUrlCheck CreateFlagging(string url, UrlVerdict verdict) => new ScriptedUrlCheck().Flag(url, verdict);

    [Fact]
    public async Task The_double_answers_Unknown_for_an_unflagged_url_and_records_every_url()
    {
        var check = new ScriptedUrlCheck().Flag("https://flagged.test/", UrlVerdict.Phishing);

        Assert.Equal(UrlVerdict.Unknown, await check.CheckAsync("https://other.test/", TestContext.Current.CancellationToken));
        Assert.Equal(UrlVerdict.Phishing, await check.CheckAsync("https://flagged.test/", TestContext.Current.CancellationToken));
        Assert.Equal(["https://other.test/", "https://flagged.test/"], check.Checked);
    }

    [Fact]
    public async Task The_hanging_double_answers_only_by_being_cancelled()
    {
        var check = new ScriptedUrlCheck { Hang = true };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.CheckAsync("https://slow.test/", timeout.Token).AsTask());
    }
}
