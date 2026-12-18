namespace Chrysalis.Codec;

/// <summary>
/// Extension methods for <see cref="NetworkType"/>.
/// </summary>
public static class NetworkTypeExtensions
{
    /// <summary>Gets the network magic of Mainnet, Preprod or Preview.</summary>
    /// <param name="networkType">The network type.</param>
    /// <returns>The network magic number.</returns>
    /// <exception cref="ArgumentOutOfRangeException">For any other network.</exception>
    public static ulong GetNetworkMagic(this NetworkType networkType) => networkType switch
    {
        NetworkType.Mainnet => (ulong)NetworkProtocolMagic.Mainnet,
        NetworkType.Preprod => (ulong)NetworkProtocolMagic.Preprod,
        NetworkType.Preview => (ulong)NetworkProtocolMagic.Preview,
        NetworkType.Testnet or NetworkType.Unknown or _ => throw new ArgumentOutOfRangeException(nameof(networkType), networkType, "Only Mainnet, Preprod and Preview have a fixed network magic.")
    };
}
