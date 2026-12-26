using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;

namespace Chrysalis.Network.Cbor.Handshake;

/// <summary>
/// Provides well-known Cardano node-to-node protocol version constants.
/// </summary>
public static class N2NVersions
{
    /// <summary>Node-to-node protocol version 11.</summary>
    public static N2NVersion V11 => new(11);
    /// <summary>Node-to-node protocol version 12.</summary>
    public static N2NVersion V12 => new(12);
    /// <summary>Node-to-node protocol version 13.</summary>
    public static N2NVersion V13 => new(13);
    /// <summary>Node-to-node protocol version 14.</summary>
    public static N2NVersion V14 => new(14);
    /// <summary>Node-to-node protocol version 15.</summary>
    public static N2NVersion V15 => new(15);
    /// <summary>Node-to-node protocol version 16, the first with Leios fetch.</summary>
    public static N2NVersion V16 => new(16);
}

/// <summary>
/// Represents a Cardano node-to-node protocol version number used during the Handshake mini-protocol.
/// </summary>
/// <param name="Value">The numeric protocol version identifier.</param>
[CborSerializable]
public partial record N2NVersion(int Value) : CborRecord
{
    /// <summary>Compares wire version numbers, ignoring preserved CBOR and decoder metadata.</summary>
    /// <param name="other">The version to compare.</param>
    /// <returns>Whether both instances identify the same numeric wire version.</returns>
    public virtual bool Equals(N2NVersion? other) => other is not null && Value == other.Value;

    /// <summary>Returns the numeric wire version's hash, independent of its CBOR memory slice.</summary>
    /// <returns>A hash of the version number.</returns>
    public override int GetHashCode() => Value.GetHashCode();
}
