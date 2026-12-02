using Avalonia.Input;
using ManagedWebEngine.Host.Avalonia;

namespace ManagedWebEngine.Host.Demo.Tests;

public sealed class PageSurfaceCursorTests
{
    [Theory]
    [InlineData(CursorKind.Default, StandardCursorType.Arrow)]
    [InlineData(CursorKind.Pointer, StandardCursorType.Hand)]
    [InlineData(CursorKind.Text, StandardCursorType.Ibeam)]
    [InlineData(CursorKind.Move, StandardCursorType.SizeAll)]
    [InlineData(CursorKind.NotAllowed, StandardCursorType.No)]
    [InlineData(CursorKind.Wait, StandardCursorType.Wait)]
    [InlineData(CursorKind.Progress, StandardCursorType.AppStarting)]
    [InlineData(CursorKind.Grab, StandardCursorType.Hand)]
    [InlineData(CursorKind.Crosshair, StandardCursorType.Cross)]
    [InlineData(CursorKind.Help, StandardCursorType.Help)]
    [InlineData(CursorKind.None, StandardCursorType.None)]
    [InlineData(CursorKind.ColResize, StandardCursorType.SizeWestEast)]
    [InlineData(CursorKind.NsResize, StandardCursorType.SizeNorthSouth)]
    [InlineData(CursorKind.SeResize, StandardCursorType.BottomRightCorner)]
    public void Css_cursors_map_to_avalonia_standard_cursors(CursorKind cursor, StandardCursorType expected) =>
        Assert.Equal(expected, PageSurface.StandardCursorOf(cursor));

    [Fact]
    public void Only_default_and_the_cursors_without_an_avalonia_counterpart_fall_back_to_the_arrow()
    {
        var arrows = Enum.GetValues<CursorKind>().Where(c => PageSurface.StandardCursorOf(c) == StandardCursorType.Arrow);

        Assert.Equal([CursorKind.Default, CursorKind.ContextMenu, CursorKind.ZoomIn, CursorKind.ZoomOut], arrows.Order());
    }
}
