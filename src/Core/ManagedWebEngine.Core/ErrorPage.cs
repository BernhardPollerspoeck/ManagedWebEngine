using System.Net;
using System.Text;

namespace ManagedWebEngine.Core;

/// <summary>The page the engine renders itself when a document cannot be loaded.</summary>
internal static class ErrorPage
{
    public static byte[] Build(string url, string title, string message)
    {
        var html = $$"""
            <!DOCTYPE html>
            <html>
            <head>
            <meta charset="utf-8">
            <title>{{WebUtility.HtmlEncode(title)}}</title>
            <style>
            html { background-color: #f4f4f5; }
            body { margin: 0; color: #27272a; font-family: sans-serif; }
            main { margin: 64px auto; max-width: 640px; padding: 24px 32px; background-color: #ffffff; border-top: 4px solid #b91c1c; }
            h1 { margin: 0 0 16px 0; font-size: 24px; color: #b91c1c; }
            p { margin: 8px 0; line-height: 1.5; }
            .url { font-family: monospace; color: #52525b; }
            </style>
            </head>
            <body>
            <main>
            <h1>{{WebUtility.HtmlEncode(title)}}</h1>
            <p>{{WebUtility.HtmlEncode(message)}}</p>
            <p class="url">{{WebUtility.HtmlEncode(url)}}</p>
            </main>
            </body>
            </html>
            """;
        return Encoding.UTF8.GetBytes(html);
    }
}
