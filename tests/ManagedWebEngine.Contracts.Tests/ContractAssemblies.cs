using System.Reflection;

namespace ManagedWebEngine.Contracts.Tests;

internal static class ContractAssemblies
{
    /// <summary>Dom, every *.Abstractions and Host.Abstractions: the public contract surface.</summary>
    public static readonly Assembly[] All =
    [
        typeof(Dom.Node).Assembly,
        typeof(Net.IHttpTransport).Assembly,
        typeof(Html.IHtmlParser).Assembly,
        typeof(Css.ICssParser).Assembly,
        typeof(ManagedWebEngine.Text.ITextShaper).Assembly,
        typeof(Images.IImageDecoder).Assembly,
        typeof(Paint.IPaintBackend).Assembly,
        typeof(Layout.ILayoutEngine).Assembly,
        typeof(Host.IEngineConnection).Assembly,
    ];

    public static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ManagedWebEngine.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("ManagedWebEngine.slnx not found above the test output folder.");
    }
}
