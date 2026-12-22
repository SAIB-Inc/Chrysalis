using Xunit;

namespace Chrysalis.Network.Tests;

/// <summary>The network tool's option parsing, with every other option given so the environment decides nothing.</summary>
public sealed class NetworkCliTests
{
    private static readonly string[] GivenOptions = ["--tcp-port", "3001", "--magic", "2", "--keepalive", "20", "--blocks", "100", "--pipeline", "50"];

    /// <summary>Options with no command run chainsync, the default the usage names.</summary>
    [Fact]
    public void TryParseOptions_OptionsOnly_DefaultsToChainSync()
    {
        Assert.True(Program.TryParseOptions(GivenOptions, out Program.Options options, out string? error), error);
        Assert.Null(error);
        Assert.Equal("CHAINSYNC", options.Command);
    }

    /// <summary>A start slot without the hash of its block is refused, not read as the origin.</summary>
    [Fact]
    public void TryParseOptions_LoneSlot_IsRefused()
    {
        Assert.False(Program.TryParseOptions(["blockfetch", "--slot", "5", .. GivenOptions], out _, out string? error));
        Assert.NotNull(error);
    }
}
