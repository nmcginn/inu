using Inu.Core.Handoff;
using Inu.Core.History;

namespace Inu.Core.Tests.Handoff;

/// <summary>Where the GUI listens for <c>inu open</c>, worked out the same way by both front ends (decision 81).</summary>
public sealed class OpenEndpointTests
{
    [Fact]
    public void On_Windows_it_is_the_named_pipe_inu_user()
    {
        Assert.Equal("inu-alice", OpenEndpoint.For(HostPlatform.Windows, "alice", @"C:\Users\alice\AppData\Local\INU"));
    }

    [Fact]
    public void On_macOS_it_is_a_socket_in_the_history_directory()
    {
        var directory = "/Users/alice/Library/Application Support/INU";

        Assert.Equal("/Users/alice/Library/Application Support/INU/inu.sock", OpenEndpoint.For(HostPlatform.MacOS, "alice", directory));
        Assert.Equal("/Users/alice/Library/Application Support/INU/inu.sock", OpenEndpoint.For(HostPlatform.MacOS, "alice", directory + "/"));
    }

    [Fact]
    public void On_Linux_it_is_a_socket_in_the_history_directory()
    {
        Assert.Equal("/home/alice/.local/share/inu/inu.sock", OpenEndpoint.For(HostPlatform.Linux, "alice", "/home/alice/.local/share/inu"));
    }

    [Fact]
    public void Without_a_data_directory_macOS_and_Linux_fall_back_to_the_named_pipe()
    {
        Assert.Equal("inu-alice", OpenEndpoint.For(HostPlatform.MacOS, "alice", null));
        Assert.Equal("inu-alice", OpenEndpoint.For(HostPlatform.Linux, "alice", ""));
    }

    [Fact]
    public void A_socket_path_too_long_for_the_platform_falls_back_to_the_named_pipe()
    {
        var deep = "/Users/" + new string('a', 60) + "/Library/Application Support/INU";

        Assert.Equal("inu-alice", OpenEndpoint.For(HostPlatform.MacOS, "alice", deep));
    }

    [Fact]
    public void A_socket_path_of_exactly_the_limit_is_kept()
    {
        var directory = "/" + new string('d', OpenEndpoint.MaxSocketPathBytes - 1 - "/inu.sock".Length);

        var endpoint = OpenEndpoint.For(HostPlatform.Linux, "alice", directory);

        Assert.Equal(OpenEndpoint.MaxSocketPathBytes, endpoint.Length);
        Assert.EndsWith("/inu.sock", endpoint, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("alice", "inu-alice")]
    [InlineData("Alice.Smith-2", "inu-Alice.Smith-2")]
    [InlineData("alice smith", "inu-alice_20smith")]
    [InlineData("alice_smith", "inu-alice_5fsmith")]
    [InlineData(@"CORP\alice", "inu-CORP_5calice")]
    [InlineData("a/b", "inu-a_2fb")]
    [InlineData("柴犬", "inu-_e6_9f_b4_e7_8a_ac")]
    [InlineData("", "inu-_")]
    public void A_user_name_becomes_a_name_with_no_separators_and_no_two_users_share_one(string user, string expected)
    {
        Assert.Equal(expected, OpenEndpoint.For(HostPlatform.Windows, user, null));
    }
}
