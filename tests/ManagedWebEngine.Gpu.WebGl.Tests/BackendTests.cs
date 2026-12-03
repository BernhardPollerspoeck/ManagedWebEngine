namespace ManagedWebEngine.Gpu.WebGl.Tests;

/// <summary>The backend without GL: no backend, so the composition roots pass none and getContext('webgl') returns null.</summary>
public sealed class BackendTests
{
    [Fact]
    public void Without_an_EGL_library_there_is_no_backend()
    {
        Assert.Null(WebGlBackend.TryCreate("libManagedWebEngineNoSuchEgl.so"));
    }
}
