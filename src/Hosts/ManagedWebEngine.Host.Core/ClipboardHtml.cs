using System.Globalization;
using System.Text;

namespace ManagedWebEngine.Host;

/// <summary>
/// HTML on the system clipboard (#1423). Windows keeps it as CF_HTML ("HTML Format"): a header with the byte offsets of the
/// HTML and of the fragment in UTF-8, then the document with the fragment between StartFragment and EndFragment comments.
/// Linux keeps the fragment as text/html. The engine's messages carry the fragment only.
/// </summary>
public static class ClipboardHtml
{
    private const string Header =
        "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";

    private const string Prefix = "<html><body>\r\n<!--StartFragment-->";
    private const string Suffix = "<!--EndFragment-->\r\n</body></html>";

    /// <summary>The fragment as CF_HTML, the text Windows' "HTML Format" holds (its offsets count UTF-8 bytes).</summary>
    public static string ToCfHtml(string fragment)
    {
        var headerLength = string.Format(CultureInfo.InvariantCulture, Header, 0, 0, 0, 0).Length;
        var startHtml = headerLength;
        var startFragment = startHtml + Encoding.UTF8.GetByteCount(Prefix);
        var endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
        var endHtml = endFragment + Encoding.UTF8.GetByteCount(Suffix);
        return string.Format(CultureInfo.InvariantCulture, Header, startHtml, endHtml, startFragment, endFragment) + Prefix + fragment + Suffix;
    }

    /// <summary>
    /// The fragment of CF_HTML (by its StartFragment and EndFragment byte offsets, else between the fragment comments); text
    /// without a CF_HTML header comes back as it is.
    /// </summary>
    public static string FromCfHtml(string cfHtml)
    {
        if (!cfHtml.StartsWith("Version:", StringComparison.Ordinal))
        {
            return cfHtml;
        }

        var bytes = Encoding.UTF8.GetBytes(cfHtml);
        if (Offset(cfHtml, "StartFragment:") is { } start && Offset(cfHtml, "EndFragment:") is { } end && start >= 0 && end >= start
            && end <= bytes.Length)
        {
            return Encoding.UTF8.GetString(bytes, start, end - start);
        }

        var from = cfHtml.IndexOf("<!--StartFragment-->", StringComparison.OrdinalIgnoreCase);
        var to = cfHtml.IndexOf("<!--EndFragment-->", StringComparison.OrdinalIgnoreCase);
        return from >= 0 && to > from ? cfHtml[(from + "<!--StartFragment-->".Length)..to] : string.Empty;
    }

    private static int? Offset(string cfHtml, string name)
    {
        var at = cfHtml.IndexOf(name, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        var end = cfHtml.IndexOf('\n', at);
        var value = cfHtml[(at + name.Length)..(end < 0 ? cfHtml.Length : end)].Trim();
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var offset) ? offset : null;
    }
}
