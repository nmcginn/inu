using Inu.Core.History;

namespace Inu.Core.Tests.History;

/// <summary>Where history lives by default on each platform (PLAN §4.4).</summary>
public sealed class HistoryLocationTests
{
    private static Func<string, string?> Env(params (string Name, string Value)[] variables) =>
        name => variables.FirstOrDefault(v => v.Name == name).Value;

    [Fact]
    public void Windows_uses_LOCALAPPDATA()
    {
        Assert.Equal(
            @"C:\Users\shiba\AppData\Local\INU",
            HistoryLocation.DefaultDirectory(HostPlatform.Windows, Env(("LOCALAPPDATA", @"C:\Users\shiba\AppData\Local"), ("HOME", "/ignored"))));
    }

    [Fact]
    public void MacOS_uses_Application_Support()
    {
        Assert.Equal(
            "/Users/shiba/Library/Application Support/INU",
            HistoryLocation.DefaultDirectory(HostPlatform.MacOS, Env(("HOME", "/Users/shiba"), ("XDG_DATA_HOME", "/ignored"))));
    }

    [Fact]
    public void Linux_uses_XDG_DATA_HOME_then_the_XDG_default()
    {
        Assert.Equal("/data/inu", HistoryLocation.DefaultDirectory(HostPlatform.Linux, Env(("XDG_DATA_HOME", "/data"), ("HOME", "/home/shiba"))));
        Assert.Equal("/home/shiba/.local/share/inu", HistoryLocation.DefaultDirectory(HostPlatform.Linux, Env(("HOME", "/home/shiba"))));
        // The XDG spec says to ignore a relative XDG_DATA_HOME.
        Assert.Equal("/home/shiba/.local/share/inu", HistoryLocation.DefaultDirectory(HostPlatform.Linux, Env(("XDG_DATA_HOME", "rel"), ("HOME", "/home/shiba"))));
    }

    [Fact]
    public void Each_platform_gets_its_own_separator_whichever_platform_asks()
    {
        Assert.Equal(@"C:\Users\shiba\AppData\Local\INU", HistoryLocation.DefaultDirectory(HostPlatform.Windows, Env(("LOCALAPPDATA", @"C:\Users\shiba\AppData\Local\"))));
        Assert.Equal("/home/shiba/.local/share/inu", HistoryLocation.DefaultDirectory(HostPlatform.Linux, Env(("HOME", "/home/shiba/"))));
    }

    [Theory]
    [InlineData(HostPlatform.Windows)]
    [InlineData(HostPlatform.MacOS)]
    [InlineData(HostPlatform.Linux)]
    public void With_no_home_in_the_environment_there_is_no_default(HostPlatform platform)
    {
        Assert.Null(HistoryLocation.DefaultDirectory(platform, Env(("HOME", ""))));
    }
}
