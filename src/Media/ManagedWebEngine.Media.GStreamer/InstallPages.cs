namespace ManagedWebEngine.Media.GStreamer;

/// <summary>
/// The page that explains how to install the missing codec plugins on this distribution (#1203), detected from
/// /etc/os-release (ID, then ID_LIKE): Ubuntu, Debian, Fedora, Arch and openSUSE, otherwise GStreamer's own Linux page.
/// </summary>
internal static class InstallPages
{
    public const string Ubuntu = "https://help.ubuntu.com/community/RestrictedFormats";
    public const string Debian = "https://wiki.debian.org/MultimediaCodecs";
    public const string Fedora = "https://docs.fedoraproject.org/en-US/quick-docs/installing-plugins-for-playing-movies-and-music/";
    public const string Arch = "https://wiki.archlinux.org/title/GStreamer";
    public const string OpenSuse = "https://en.opensuse.org/SDB:Installing_codecs_from_Packman_repositories";
    public const string Generic = "https://gstreamer.freedesktop.org/documentation/installing/on-linux.html";

    /// <summary>The page for the system this runs on.</summary>
    public static string ForThisSystem()
    {
        try
        {
            return For(File.Exists("/etc/os-release") ? File.ReadAllText("/etc/os-release") : string.Empty);
        }
        catch (IOException)
        {
            return Generic;
        }
        catch (UnauthorizedAccessException)
        {
            return Generic;
        }
    }

    /// <summary>The page for the distribution the text of an os-release file names.</summary>
    public static string For(string osRelease)
    {
        string? id = null;
        string? idLike = null;
        foreach (var line in osRelease.Split('\n'))
        {
            var equals = line.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim().Trim('"', '\'').ToLowerInvariant();
            if (key == "ID")
            {
                id = value;
            }
            else if (key == "ID_LIKE")
            {
                idLike = value;
            }
        }

        foreach (var name in new[] { id }.Concat(idLike?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? []))
        {
            switch (name)
            {
                case "ubuntu":
                    return Ubuntu;
                case "debian":
                    return Debian;
                case "fedora":
                    return Fedora;
                case "arch":
                    return Arch;
                case not null when name.StartsWith("opensuse", StringComparison.Ordinal) || name == "suse":
                    return OpenSuse;
            }
        }

        return Generic;
    }
}
