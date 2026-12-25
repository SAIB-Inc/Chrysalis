using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;

namespace Chrysalis.Network.Cbor.Handshake;

/// <summary>
/// CBOR-encoded parameters for a node-to-node protocol version, exchanged during the Handshake mini-protocol.
/// </summary>
/// <param name="NetworkMagic">The network magic number identifying the Cardano network (e.g., mainnet, testnet).</param>
/// <param name="InitiatorOnlyDiffusionMode">Whether the node operates in initiator-only diffusion mode.</param>
/// <param name="PeerSharing">The peer sharing mode (0 = no sharing). Available from protocol version 11 onward.</param>
/// <param name="Query">Whether this connection is a version query only. If true, the connection will be closed after the handshake.</param>
[CborSerializable]
[CborList]
public partial record N2NVersionData(
    [CborOrder(0)] ulong NetworkMagic,
    [CborOrder(1)] bool InitiatorOnlyDiffusionMode,
    [CborOrder(2)] int PeerSharing,
    [CborOrder(3)] bool Query
) : CborRecord
{
    /// <summary>Creates the version data with its fifth item.</summary>
    /// <param name="networkMagic">The network magic number identifying the Cardano network (e.g., mainnet, testnet).</param>
    /// <param name="initiatorOnlyDiffusionMode">Whether the node operates in initiator-only diffusion mode.</param>
    /// <param name="peerSharing">The peer sharing mode (0 = no sharing).</param>
    /// <param name="query">Whether this connection is a version query only.</param>
    /// <param name="perasSupport">Whether the node supports Peras; null writes the four items of the versions before it.</param>
    public N2NVersionData(ulong networkMagic, bool initiatorOnlyDiffusionMode, int peerSharing, bool query, bool? perasSupport)
        : this(networkMagic, initiatorOnlyDiffusionMode, peerSharing, query) => PerasSupport = perasSupport;

    /// <summary>
    /// Gets whether the node supports Peras, or null when the version has no such item. Only a node with its experimental versions on lists a version that has one:
    /// version 16 on cardano-node 11.2.4, version 17 on cardano-node 12.0.0.
    /// </summary>
    [CborOrder(4)] public bool? PerasSupport { get; }

    /// <summary>Creates a new <see cref="N2NVersionData"/> of four items from values.</summary>
    /// <param name="networkMagic">The network magic number identifying the Cardano network (e.g., mainnet, testnet).</param>
    /// <param name="initiatorOnlyDiffusionMode">Whether the node operates in initiator-only diffusion mode.</param>
    /// <param name="peerSharing">The peer sharing mode (0 = no sharing).</param>
    /// <param name="query">Whether this connection is a version query only.</param>
    public static N2NVersionData Create(ulong networkMagic, bool initiatorOnlyDiffusionMode, int peerSharing, bool query) =>
        Create(networkMagic, initiatorOnlyDiffusionMode, peerSharing, query, null);
}
