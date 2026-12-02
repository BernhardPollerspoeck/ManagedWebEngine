using System.Globalization;

namespace ManagedWebEngine.Net.Cookies;

/// <summary>A parsed Set-Cookie line before the storage model: the attributes as they were given (RFC 6265bis, section 5.6).</summary>
internal sealed record SetCookie(string Name, string Value)
{
    public DateTimeOffset? Expires { get; init; }

    /// <summary>The Max-Age in seconds; zero or less means "expire now". Wins over <see cref="Expires"/>.</summary>
    public long? MaxAge { get; init; }

    /// <summary>The Domain attribute without a leading dot, in lower case; null if absent.</summary>
    public string? Domain { get; init; }

    /// <summary>The Path attribute; null if absent or not starting with "/".</summary>
    public string? Path { get; init; }

    public bool Secure { get; init; }

    public bool HttpOnly { get; init; }

    public CookieSameSite SameSite { get; init; }

    /// <summary>True if a SameSite attribute was given (even an unknown value).</summary>
    public bool HasSameSite { get; init; }
}

/// <summary>Parses one Set-Cookie header value after RFC 6265bis, section 5.6, and cookie dates after section 5.1.1.</summary>
internal static class SetCookieParser
{
    private const int MaxNameValueLength = 4096;
    private const int MaxAttributeValueLength = 1024;

    /// <summary>The parsed cookie, or null if the line must be ignored.</summary>
    public static SetCookie? Parse(string line)
    {
        if (line.Any(IsForbiddenControl))
        {
            return null;
        }

        var semicolon = line.IndexOf(';');
        var nameValue = semicolon < 0 ? line : line[..semicolon];
        var attributes = semicolon < 0 ? string.Empty : line[(semicolon + 1)..];

        string name, value;
        var equals = nameValue.IndexOf('=');
        if (equals < 0)
        {
            name = string.Empty;
            value = Trim(nameValue);
        }
        else
        {
            name = Trim(nameValue[..equals]);
            value = Trim(nameValue[(equals + 1)..]);
        }

        if ((name.Length == 0 && value.Length == 0) || name.Length + value.Length > MaxNameValueLength)
        {
            return null;
        }

        var cookie = new SetCookie(name, value);
        foreach (var attribute in attributes.Split(';'))
        {
            var separator = attribute.IndexOf('=');
            var attributeName = Trim(separator < 0 ? attribute : attribute[..separator]);
            var attributeValue = separator < 0 ? string.Empty : Trim(attribute[(separator + 1)..]);
            if (attributeValue.Length > MaxAttributeValueLength)
            {
                continue;
            }

            switch (attributeName.ToLowerInvariant())
            {
                case "expires" when ParseCookieDate(attributeValue) is { } expires:
                    cookie = cookie with { Expires = expires };
                    break;
                case "max-age" when ParseMaxAge(attributeValue) is { } maxAge:
                    cookie = cookie with { MaxAge = maxAge };
                    break;
                case "domain" when attributeValue.Length > 0:
                    cookie = cookie with { Domain = attributeValue.TrimStart('.').ToLowerInvariant() };
                    break;
                case "path":
                    cookie = cookie with { Path = attributeValue.StartsWith('/') ? attributeValue : null };
                    break;
                case "secure":
                    cookie = cookie with { Secure = true };
                    break;
                case "httponly":
                    cookie = cookie with { HttpOnly = true };
                    break;
                case "samesite":
                    cookie = cookie with { SameSite = SameSiteOf(attributeValue), HasSameSite = true };
                    break;
            }
        }

        return cookie;
    }

    private static CookieSameSite SameSiteOf(string value) => value.ToLowerInvariant() switch
    {
        "strict" => CookieSameSite.Strict,
        "none" => CookieSameSite.None,
        _ => CookieSameSite.Lax,
    };

    private static long? ParseMaxAge(string value)
    {
        if (value.Length == 0 || !(char.IsAsciiDigit(value[0]) || value[0] == '-') || !value[1..].All(char.IsAsciiDigit) || value == "-")
        {
            return null;
        }

        // Saturate very long numbers instead of rejecting them.
        return long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds)
            ? seconds
            : value[0] == '-' ? long.MinValue : long.MaxValue;
    }

    /// <summary>The cookie-date algorithm of RFC 6265bis, section 5.1.1; null if the date is invalid.</summary>
    internal static DateTimeOffset? ParseCookieDate(string text)
    {
        int? hour = null, minute = null, second = null, day = null, month = null, year = null;
        foreach (var token in Tokens(text))
        {
            if (hour is null && TryTime(token, out var h, out var m, out var s))
            {
                (hour, minute, second) = (h, m, s);
            }
            else if (day is null && TryDigits(token, 1, 2, out var d))
            {
                day = d;
            }
            else if (month is null && MonthOf(token) is { } mo)
            {
                month = mo;
            }
            else if (year is null && TryDigits(token, 2, 4, out var y))
            {
                year = y;
            }
        }

        if (hour is null || day is null || month is null || year is null)
        {
            return null;
        }

        var fullYear = year.Value switch
        {
            >= 70 and <= 99 => year.Value + 1900,
            >= 0 and <= 69 => year.Value + 2000,
            _ => year.Value,
        };
        if (day is < 1 or > 31 || fullYear < 1601 || hour > 23 || minute > 59 || second > 59
            || day > DateTime.DaysInMonth(fullYear, month.Value))
        {
            return null;
        }

        return new DateTimeOffset(fullYear, month.Value, day.Value, hour.Value, minute!.Value, second!.Value, TimeSpan.Zero);
    }

    private static IEnumerable<string> Tokens(string text)
    {
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i == text.Length || IsDelimiter(text[i]))
            {
                if (i > start)
                {
                    yield return text[start..i];
                }

                start = i + 1;
            }
        }
    }

    // delimiter = %x09 / %x20-2F / %x3B-40 / %x5B-60 / %x7B-7E
    private static bool IsDelimiter(char c) =>
        c == '\t' || c is >= ' ' and <= '/' || c is >= ';' and <= '@' || c is >= '[' and <= '`' || c is >= '{' and <= '~';

    private static bool TryDigits(string token, int min, int max, out int value)
    {
        var count = 0;
        while (count < token.Length && char.IsAsciiDigit(token[count]))
        {
            count++;
        }

        value = 0;
        return count >= min && count <= max && int.TryParse(token.AsSpan(0, count), CultureInfo.InvariantCulture, out value);
    }

    // hms-time = time-field ":" time-field ":" time-field, time-field = 1*2DIGIT, then optionally a non-digit and anything.
    private static bool TryTime(string token, out int hour, out int minute, out int second)
    {
        hour = minute = second = 0;
        var parts = token.Split(':', 3);
        if (parts.Length != 3 || !TryField(parts[0], whole: true, out hour) || !TryField(parts[1], whole: true, out minute))
        {
            return false;
        }

        return TryField(parts[2], whole: false, out second);

        static bool TryField(string field, bool whole, out int value)
        {
            var count = 0;
            while (count < field.Length && char.IsAsciiDigit(field[count]))
            {
                count++;
            }

            value = 0;
            return count is 1 or 2 && (!whole || count == field.Length)
                && int.TryParse(field.AsSpan(0, count), CultureInfo.InvariantCulture, out value);
        }
    }

    private static int? MonthOf(string token)
    {
        if (token.Length < 3)
        {
            return null;
        }

        var index = Array.IndexOf(Months, token[..3].ToLowerInvariant());
        return index < 0 ? null : index + 1;
    }

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    private static string Trim(string text) => text.Trim(' ', '\t');

    // %x00-08 / %x0A-1F / %x7F are not allowed anywhere in a Set-Cookie line.
    private static bool IsForbiddenControl(char c) => c is < '\t' or (> '\t' and < ' ') or '\x7F';
}
