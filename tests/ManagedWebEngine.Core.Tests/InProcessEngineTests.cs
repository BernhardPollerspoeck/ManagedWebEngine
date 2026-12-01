using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core.Tests;

public sealed class InProcessEngineTests
{
    [Fact]
    public async Task CreatePage_is_answered_with_PageCreated()
    {
        await using var connection = InProcessEngine.Start(Fakes.Services());
        var page = new PageId(1);

        await connection.SendAsync(new CreatePage(page, 800, 600, 1), TestContext.Current.CancellationToken);

        Assert.Equal(new PageCreated(page), await ReadOneAsync(connection));
    }

    [Fact]
    public async Task Navigate_fails_cleanly_until_navigation_is_wired()
    {
        await using var connection = InProcessEngine.Start(Fakes.Services());
        var page = new PageId(1);
        var navigation = new NavigationId(7);

        await connection.SendAsync(new CreatePage(page, 800, 600, 1), TestContext.Current.CancellationToken);
        await connection.SendAsync(new Navigate(page, navigation, "https://example.test/"), TestContext.Current.CancellationToken);

        await ReadOneAsync(connection);
        var failed = Assert.IsType<NavigationFailed>(await ReadOneAsync(connection));
        Assert.Equal(navigation, failed.Navigation);
        Assert.Equal("https://example.test/", failed.Url);
    }

    [Fact]
    public async Task A_message_for_an_unknown_page_is_an_engine_fault()
    {
        await using var connection = InProcessEngine.Start(Fakes.Services());

        await connection.SendAsync(new Resize(new PageId(9), 10, 10, 1), TestContext.Current.CancellationToken);

        var fault = Assert.IsType<EngineFault>(await ReadOneAsync(connection));
        Assert.Equal(new PageId(9), fault.Page);
    }

    [Fact]
    public void Frame_buffers_hand_out_and_release_pixel_buffers()
    {
        var pool = new FrameBufferPool();
        var first = pool.Allocate(stride: 8, height: 2);
        pool.GetBuffer(first)[3] = 42;

        Assert.Equal(16, pool.GetPixels(first).Length);
        Assert.Equal(42, pool.GetPixels(first)[3]);

        pool.Release(first);
        var reused = pool.Allocate(stride: 4, height: 1);

        Assert.Equal(first.BufferIndex, reused.BufferIndex);
        Assert.Equal(4, reused.ByteLength);
    }

    private static async Task<EngineMessage> ReadOneAsync(IEngineConnection connection)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            return message;
        }

        throw new InvalidOperationException("The connection ended.");
    }
}
