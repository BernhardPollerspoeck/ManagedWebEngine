using System.Globalization;
using System.Net;
using System.Text;
using ManagedWebEngine.Net;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page the engine renders itself when the server certificate of a document is invalid (#1300), in the look of the URL
/// check's warning page: the reason in plain words, the host name, "Back to safety", and under "Advanced" the certificate's
/// issuer, subject, validity and SHA-256 fingerprint with "Continue to host (unsafe)", which an HSTS host does not get. The
/// buttons are links to two about: URLs that only this page acts on (Page.FollowLink).
/// </summary>
internal static class CertificateWarningPage
{
    public const string BackAction = "about:certificate-error-back";

    public const string ContinueAction = "about:certificate-error-continue";

    public const string Title = "Your connection is not private";

    public static bool IsAction(string url) => url is BackAction or ContinueAction;

    public static string ReasonText(CertificateErrorReason reason) => reason switch
    {
        CertificateErrorReason.Expired => "The site's security certificate has expired.",
        CertificateErrorReason.NotYetValid => "The site's security certificate is not valid yet.",
        CertificateErrorReason.NameMismatch => "The site's security certificate was issued for another site, not for this address.",
        CertificateErrorReason.Untrusted => "The site's security certificate is not trusted: it is self-signed or issued by an authority this computer does not trust.",
        CertificateErrorReason.IncompleteChain => "The site's security certificate cannot be checked: the server did not send the certificates that link it to a trusted authority.",
        _ => "The site's security certificate is not valid.",
    };

    /// <summary>The console's words for a subresource or WebSocket refused for its certificate.</summary>
    public static string ConsoleText(CertificateError certificate) =>
        $"the certificate of {certificate.Host} is invalid ({certificate.Reason}): {ReasonText(certificate.Reason)}";

    public static byte[] Build(CertificateError certificate, bool canContinue)
    {
        var host = WebUtility.HtmlEncode(certificate.Host);
        // Eight bytes per group, the groups apart by spaces: the 95 characters break into lines in a narrow window.
        var fingerprint = string.Join(' ', certificate.Sha256Fingerprint.Chunk(16)
            .Select(group => string.Join(':', group.Chunk(2).Select(pair => new string(pair)))));
        var proceed = canContinue
            ? $"""<p><a class="continue" href="{ContinueAction}">Continue to {host} (unsafe)</a></p>"""
            : $"<p>You cannot continue to {host}: the site asks to be visited only over a valid secure connection (HSTS).</p>";
        var html = $$"""
            <!DOCTYPE html>
            <html>
            <head>
            <meta charset="utf-8">
            <title>{{Title}}</title>
            <style>
            html { height: 100%; background-color: #b91c1c; }
            body { margin: 0; color: #ffffff; font-family: sans-serif; }
            main { margin: 64px auto; max-width: 640px; padding: 24px 32px; }
            h1 { margin: 0 0 16px 0; font-size: 28px; }
            p { margin: 8px 0; line-height: 1.5; }
            .host { font-family: monospace; color: #fee2e2; word-break: break-all; }
            .actions { margin-top: 32px; }
            .actions a, a.continue { display: inline-block; padding: 10px 18px; margin-right: 12px; text-decoration: none; border-radius: 4px; }
            .back { background-color: #ffffff; color: #b91c1c; font-weight: bold; }
            a.continue { color: #ffffff; border: 1px solid #fecaca; }
            details { margin-top: 24px; }
            summary { cursor: pointer; color: #fee2e2; }
            dl { margin: 12px 0; }
            dt { font-weight: bold; margin-top: 8px; }
            dd { margin: 0; font-family: monospace; color: #fee2e2; word-break: break-all; }
            </style>
            </head>
            <body>
            <main>
            <h1>{{Title}}</h1>
            <p>{{WebUtility.HtmlEncode(ReasonText(certificate.Reason))}}</p>
            <p class="host">{{host}}</p>
            <p>Someone may be trying to read or change what you send to this site, for example passwords or messages.</p>
            <div class="actions"><a class="back" href="{{BackAction}}">Back to safety</a></div>
            <details>
            <summary>Advanced</summary>
            <dl>
            <dt>Issuer</dt><dd>{{WebUtility.HtmlEncode(certificate.Issuer)}}</dd>
            <dt>Subject</dt><dd>{{WebUtility.HtmlEncode(certificate.Subject)}}</dd>
            <dt>Valid</dt><dd>{{Date(certificate.NotBefore)}} to {{Date(certificate.NotAfter)}}</dd>
            <dt>SHA-256 fingerprint</dt><dd>{{fingerprint}}</dd>
            </dl>
            {{proceed}}
            </details>
            </main>
            </body>
            </html>
            """;
        return Encoding.UTF8.GetBytes(html);
    }

    private static string Date(DateTimeOffset date) => date.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
