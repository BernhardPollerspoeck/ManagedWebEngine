namespace ManagedWebEngine.Media.GStreamer.Tests;

/// <summary>The installation page of the missing plugins, detected from the text of /etc/os-release.</summary>
public sealed class InstallPagesTests
{
    [Theory]
    [InlineData("NAME=\"Ubuntu\"\nID=ubuntu\nID_LIKE=debian\n", InstallPages.Ubuntu)]
    [InlineData("ID=linuxmint\nID_LIKE=\"ubuntu debian\"\n", InstallPages.Ubuntu)]
    [InlineData("PRETTY_NAME=\"Debian GNU/Linux 13 (trixie)\"\nID=debian\n", InstallPages.Debian)]
    [InlineData("ID=fedora\nVERSION_ID=43\n", InstallPages.Fedora)]
    [InlineData("ID=arch\n", InstallPages.Arch)]
    [InlineData("ID=manjaro\nID_LIKE=arch\n", InstallPages.Arch)]
    [InlineData("ID=\"opensuse-tumbleweed\"\nID_LIKE=\"opensuse suse\"\n", InstallPages.OpenSuse)]
    [InlineData("ID=opensuse-leap\n", InstallPages.OpenSuse)]
    [InlineData("ID=alpine\n", InstallPages.Generic)]
    [InlineData("", InstallPages.Generic)]
    public void The_distribution_of_os_release_picks_its_installation_page(string osRelease, string expected) =>
        Assert.Equal(expected, InstallPages.For(osRelease));
}
