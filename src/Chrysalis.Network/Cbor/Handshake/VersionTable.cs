using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;
using SAIB.Cbor;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Network.Cbor.Handshake;

/// <summary>
/// Union type representing a table of supported protocol versions and their parameters, used during the Handshake mini-protocol.
/// </summary>
[CborSerializable]
[CborUnion]
public closed partial record VersionTable : CborRecord
{
    /// <summary>Reads a <see cref="VersionTable"/> and reports the number of bytes consumed.</summary>
    public static VersionTable Read(ReadOnlyMemory<byte> data, out int bytesConsumed)
    {
        bool nodeToClient;
        try
        {
            nodeToClient = IsNodeToClientMap(new CborReader(data.Span), data, emptyIsNodeToClient: true);
        }
        catch (CborException error)
        {
            throw CborError.Wrap(error, data, nameof(VersionTable), "handshake version table");
        }
        return nodeToClient ? N2CVersionTable.Read(data, out bytesConsumed) : N2NVersionTable.Read(data, out bytesConsumed);
    }

    internal static bool IsNodeToClientMap(CborReader reader, ReadOnlyMemory<byte> data, bool emptyIsNodeToClient)
    {
        int offset = data.Length - reader.Buffer.Length;
        reader.ReadBeginMap();
        int count = reader.ReadSize();
        if (count < 0)
        {
            throw CborError.Decode(data, offset, nameof(VersionTable), "definite handshake version table");
        }
        return count == 0 ? emptyIsNodeToClient : ReadVersionFamily(reader, data);
    }

    internal static bool ReadVersionFamily(CborReader reader, ReadOnlyMemory<byte> data)
    {
        int offset = data.Length - reader.Buffer.Length;
        int version = reader.ReadInt32();
        return version switch
        {
            >= FirstNodeToClientVersion and <= LastNodeToClientVersion => true,
            >= 0 and < FirstNodeToClientVersion => false,
            _ => throw CborError.Decode(data, offset, nameof(VersionTable), "handshake version in 0–65535", version)
        };
    }

    internal const int FirstNodeToClientVersion = 32768;
    internal const int LastNodeToClientVersion = 65535;
}

/// <summary>
/// A version table mapping node-to-client protocol versions to their corresponding parameters.
/// </summary>
/// <param name="Value">The dictionary mapping each node-to-client version to its negotiation parameters.</param>
[CborSerializable]
public partial record N2CVersionTable([CborDefinite] Dictionary<N2CVersion, N2CVersionData> Value) : VersionTable;

/// <summary>
/// A version table mapping node-to-node protocol versions to their corresponding parameters.
/// </summary>
/// <param name="Value">The dictionary mapping each node-to-node version to its negotiation parameters.</param>
[CborSerializable]
public partial record N2NVersionTable([CborDefinite] Dictionary<N2NVersion, N2NVersionData> Value) : VersionTable;

/// <summary>
/// Factory methods for constructing commonly used Ouroboros Handshake version tables.
/// </summary>
public static class VersionTables
{
    /// <summary>
    /// Creates the default node-to-client offer: versions 16 through 23, each with the given network magic and query mode off.
    /// </summary>
    /// <param name="networkMagic">The network magic number.</param>
    /// <returns>A new <see cref="N2CVersionTable"/> offering V16 through V23.</returns>
    public static N2CVersionTable N2cV16ToV23(ulong networkMagic) => new(new()
        {
            {N2CVersions.V16, new N2CVersionData(networkMagic, false)},
            {N2CVersions.V17, new N2CVersionData(networkMagic, false)},
            {N2CVersions.V18, new N2CVersionData(networkMagic, false)},
            {N2CVersions.V19, new N2CVersionData(networkMagic, false)},
            {N2CVersions.V20, new N2CVersionData(networkMagic, false)},
            {N2CVersions.V21, new N2CVersionData(networkMagic, false)},
            {N2CVersions.V22, new N2CVersionData(networkMagic, false)},
            {N2CVersions.V23, new N2CVersionData(networkMagic, false)}
        });

    /// <summary>
    /// Creates a node-to-node version table proposing versions 11 through 16.
    /// </summary>
    /// <remarks>
    /// Declares <c>InitiatorOnlyDiffusionMode = true</c>: this client only initiates the
    /// chain-sync/block-fetch/tx-submission/keep-alive mini-protocols and does not service responder duties.
    /// A P2P node (e.g. cardano-node 11+) that negotiates InitiatorAndResponder would promote
    /// the connection to a hot peer and initiate protocols back toward us; no responder side
    /// is subscribed, so the connection ends. Keep this <c>true</c> unless responder-side
    /// protocols are implemented.
    /// </remarks>
    /// <param name="networkMagic">The network magic number.</param>
    /// <returns>A new <see cref="N2NVersionTable"/> with versions V11 through V16.</returns>
    public static N2NVersionTable N2nV11AndAbove(ulong networkMagic) => new(new()
        {
            {N2NVersions.V11, new N2NVersionData(networkMagic, true, 0, false)},
            {N2NVersions.V12, new N2NVersionData(networkMagic, true, 0, false)},
            {N2NVersions.V13, new N2NVersionData(networkMagic, true, 0, false)},
            {N2NVersions.V14, new N2NVersionData(networkMagic, true, 0, false)},
            {N2NVersions.V15, new N2NVersionData(networkMagic, true, 0, false)},
            {N2NVersions.V16, new N2NVersionData(networkMagic, true, 0, false)},
        });
}
