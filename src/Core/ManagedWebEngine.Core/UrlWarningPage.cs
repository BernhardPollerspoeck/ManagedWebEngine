using System.Net;
using System.Text;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page the engine renders itself when the host's URL check flags a URL (#1194): what was found, the URL, and the
/// buttons "Back to safety" and "Continue anyway". The buttons are links to two about: URLs that only this page acts on
/// (Page.FollowLink); anywhere else they are ordinary links.
/// </summary>
internal static class UrlWarningPage
{
    public const string BackAction = "about:unsafe-url-back";

    public const string ContinueAction = "about:unsafe-url-continue";

    public static bool IsAction(string url) => url is BackAction or ContinueAction;

    public static (string Title, string Message) TextOf(UrlThreat threat) => threat switch
    {
        UrlThreat.Malware => ("This site may harm your computer",
            "The site at this address is reported to spread malware: programs that can steal or delete your data."),
        UrlThreat.Phishing => ("Deceptive site ahead",
            "The site at this address is reported as phishing: it may trick you into giving away passwords, card numbers or other personal data."),
        _ => ("This site may install unwanted software",
            "The site at this address is reported to offer programs that change your browser or computer without asking."),
    };

    public static byte[] Build(string url, string title, string message)
    {
        var html = $$"""
            <!DOCTYPE html>
            <html>
            <head>
            <meta charset="utf-8">
            <title>{{WebUtility.HtmlEncode(title)}}</title>
            <style>
            html { height: 100%; background-color: #b91c1c; }
            body { margin: 0; color: #ffffff; font-family: sans-serif; }
            main { margin: 64px auto; max-width: 640px; padding: 24px 32px; }
            h1 { margin: 0 0 16px 0; font-size: 28px; }
            p { margin: 8px 0; line-height: 1.5; }
            .url { font-family: monospace; color: #fee2e2; word-break: break-all; }
            .actions { margin-top: 32px; }
            .actions a { display: inline-block; padding: 10px 18px; margin-right: 12px; text-decoration: none; border-radius: 4px; }
            .back { background-color: #ffffff; color: #b91c1c; font-weight: bold; }
            .continue { color: #ffffff; border: 1px solid #fecaca; }
            </style>
            </head>
            <body>
            <main>
            <h1>{{WebUtility.HtmlEncode(title)}}</h1>
            <p>{{WebUtility.HtmlEncode(message)}}</p>
            <p class="url">{{WebUtility.HtmlEncode(url)}}</p>
            <p>The application's URL check flagged this address, so the page was not loaded.</p>
            <div class="actions"><a class="back" href="{{BackAction}}">Back to safety</a><a class="continue" href="{{ContinueAction}}">Continue anyway</a></div>
            </main>
            </body>
            </html>
            """;
        return Encoding.UTF8.GetBytes(html);
    }
}
