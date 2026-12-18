namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// Drags from the operating system through the web view core (#1424): the files go to the engine by their paths (folders and
/// relative paths left out, nothing read on the UI thread), the point in device px, and the wrapper gets back the effect the
/// engine answered last, none again after a leave or a new drag.
/// </summary>
public sealed class DragFromSystemTests
{
    private static readonly PageId Page = CoreHarness.Page;

    [Fact]
    public async Task Files_go_by_their_paths_folders_are_left_out_and_the_answered_effect_comes_back()
    {
        await using var harness = CoreHarness.Start(scale: 2);
        var folder = Directory.CreateTempSubdirectory("mwe-drag-").FullName;
        var file = Path.Combine(folder, "photo.png");
        await File.WriteAllBytesAsync(file, [1, 2, 3], TestContext.Current.CancellationToken);
        try
        {
            var allowed = DragEffects.Copy | DragEffects.Link;
            Assert.Equal(DragEffects.None, harness.Core.DragFromSystem(ExternalDragAction.Enter, 10, 20, [file, folder, "relative.txt"], allowed, "text"));
            Assert.Equal(new ExternalDrag(Page, ExternalDragAction.Enter, 20, 40, allowed, Modifiers.None, "text", [new ChosenFile(file)]),
                harness.Engine.Sent[^1]);

            harness.Deliver(new DropEffectChanged(Page, DragEffects.Copy));
            Assert.Equal(DragEffects.Copy, harness.Core.DropEffect);
            Assert.Equal(DragEffects.Copy, harness.Core.DragFromSystem(ExternalDragAction.Over, 11, 21, [file], allowed, null, Modifiers.Shift));
            Assert.Equal(new ExternalDrag(Page, ExternalDragAction.Over, 22, 42, allowed, Modifiers.Shift, "", [new ChosenFile(file)]),
                harness.Engine.Sent[^1]);

            Assert.Equal(DragEffects.None, harness.Core.DragFromSystem(ExternalDragAction.Leave, 0, 0, [], DragEffects.None));
            Assert.Equal(DragEffects.None, harness.Core.DropEffect);
            var leave = Assert.IsType<ExternalDrag>(harness.Engine.Sent[^1]);
            Assert.Null(leave.Paths);

            // The drop passes only the path; the engine reads the file.
            harness.Core.DragFromSystem(ExternalDragAction.Enter, 10, 20, [file], allowed, null);
            harness.Deliver(new DropEffectChanged(Page, DragEffects.Link));
            Assert.Equal(DragEffects.Link, harness.Core.DragFromSystem(ExternalDragAction.Drop, 10, 20, [file], allowed, null));
            var drop = Assert.IsType<ExternalDrag>(harness.Engine.Sent[^1]);
            Assert.Equal((ExternalDragAction.Drop, new ChosenFile(file)), (drop.Action, Assert.Single(drop.Paths!)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
