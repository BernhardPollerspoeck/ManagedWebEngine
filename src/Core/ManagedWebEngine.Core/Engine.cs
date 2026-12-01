using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// The engine side of the host messages. Skeleton: owns the engine thread and the pages and answers the page
/// lifecycle messages. Navigation, loading, the rendering update and input are the Core wiring work package's (WP 14).
/// </summary>
internal sealed class Engine : IAsyncDisposable
{
    private readonly InProcessConnection _connection;
    private readonly EngineThread _thread;
    private readonly Dictionary<PageId, PageState> _pages = [];

    public Engine(EngineServices services, InProcessConnection connection)
    {
        Services = services;
        _connection = connection;
        _thread = new EngineThread("ManagedWebEngine engine thread", afterTask: null, onError: ReportFault);
    }

    public EngineServices Services { get; }

    /// <summary>Queues a host message as a task of the engine thread.</summary>
    public void Enqueue(HostMessage message) => _thread.Post(() => Handle(message));

    public ValueTask DisposeAsync()
    {
        _thread.Dispose();
        _thread.Join(TimeSpan.FromSeconds(5));
        return ValueTask.CompletedTask;
    }

    private void Handle(HostMessage message)
    {
        switch (message)
        {
            case CreatePage create:
                _pages[create.Page] = new PageState(create.Width, create.Height, create.DeviceScale);
                _connection.Publish(new PageCreated(create.Page));
                break;

            case ClosePage close:
                _pages.Remove(close.Page);
                break;

            case Resize resize when _pages.TryGetValue(resize.Page, out var page):
                page.Width = resize.Width;
                page.Height = resize.Height;
                page.DeviceScale = resize.DeviceScale;
                break;

            case Navigate navigate when _pages.ContainsKey(navigate.Page):
                _connection.Publish(new NavigationFailed(navigate.Page, navigate.Navigation, navigate.Url, NavigationError.Other,
                    "This engine build cannot load pages yet: navigation comes with the Core wiring."));
                break;

            case FrameAck:
                break;

            case { } other when !_pages.ContainsKey(other.Page):
                _connection.Publish(new EngineFault(other.Page, $"{other.GetType().Name} for an unknown page."));
                break;
        }
    }

    private void ReportFault(Exception exception) =>
        _connection.Publish(new EngineFault(new PageId(0), exception.Message));

    private sealed class PageState(int width, int height, float deviceScale)
    {
        public int Width { get; set; } = width;

        public int Height { get; set; } = height;

        public float DeviceScale { get; set; } = deviceScale;
    }
}
