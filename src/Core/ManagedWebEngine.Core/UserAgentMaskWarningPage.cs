using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page the engine shows when the host asks for it (<see cref="Host.ShowUserAgentMaskWarning"/>, #1274): why the site
/// turned the browser away under its own name, both identities, and the buttons <c>#ua-mask-accept</c> ("Continue as
/// Firefox") and <c>#ua-mask-cancel</c>. German under a German UI culture, English otherwise; its <c>data-slot</c> elements
/// are filled HTML-encoded. Only this page's buttons act (Page.Click, by mouse and keyboard, also with scripts off).
/// </summary>
internal static partial class UserAgentMaskWarningPage
{
    public const string AcceptId = "ua-mask-accept";

    public const string CancelId = "ua-mask-cancel";

    public const string MaskName = "Firefox";

    public static byte[] Build(CultureInfo culture, string site, string ownName, string ownUserAgent, string maskUserAgent)
    {
        var language = culture.TwoLetterISOLanguageName == "de" ? "de" : "en";
        using var stream = typeof(UserAgentMaskWarningPage).Assembly.GetManifestResourceStream($"ManagedWebEngine.Core.Pages.ua-mask-warning.{language}.html")
            ?? throw new InvalidOperationException("The mask warning page is missing from the assembly.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var template = reader.ReadToEnd();
        var html = Slot().Replace(template, match =>
        {
            var value = match.Groups["slot"].Value switch
            {
                "site" => site,
                "own-name" => ownName,
                "mask-name" => MaskName,
                "own-ua" => ownUserAgent,
                "mask-ua" => maskUserAgent,
                _ => null,
            };
            return value is null ? match.Value : match.Groups["open"].Value + WebUtility.HtmlEncode(value) + match.Groups["close"].Value;
        });
        return Encoding.UTF8.GetBytes(html);
    }

    // An element with a data-slot attribute and only text inside.
    [GeneratedRegex("""(?<open><(?<tag>[a-z]+)\b[^>]*\bdata-slot="(?<slot>[a-z-]+)"[^>]*>)[^<]*(?<close></\k<tag>>)""")]
    private static partial Regex Slot();
}
