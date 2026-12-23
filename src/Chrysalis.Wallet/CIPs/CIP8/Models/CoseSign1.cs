using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;
using Chrysalis.Wallet.CIPs.CIP8.Extensions;

namespace Chrysalis.Wallet.CIPs.CIP8.Models;

/// <summary>
/// COSE_Sign1 message for single signer.
/// See RFC 8152 Section 4.2.
/// </summary>
[CborSerializable]
[CborList]
public partial record CoseSign1(
    [CborOrder(0)] byte[] ProtectedHeaders,
    [CborOrder(1)] CborMap UnprotectedHeaders,
    [CborOrder(2)][CborNullable] byte[]? Payload,
    [CborOrder(3)] byte[] Signature
) : CborRecord
{
    /// <summary>
    /// Converts the COSE message to its CBOR byte representation.
    /// </summary>
    /// <returns>The CBOR-encoded bytes.</returns>
    public byte[] ToCbor() => CborSerializer.Serialize(this);

    /// <summary>
    /// Deserializes a CoseSign1 from CBOR bytes.
    /// </summary>
    /// <param name="cbor">The CBOR-encoded bytes to deserialize.</param>
    /// <returns>A deserialized CoseSign1 instance.</returns>
    public static CoseSign1 FromCbor(byte[] cbor)
    {
        ArgumentNullException.ThrowIfNull(cbor);

        return CborSerializer.Deserialize<CoseSign1>(cbor);
    }

    /// <summary>
    /// Parses a CIP-8 formatted message: the <c>cms_</c> prefix, canonical Base64Url data and a 6-character checksum.
    /// </summary>
    /// <param name="cip8Message">The CIP-8 formatted string to parse.</param>
    /// <returns>A deserialized CoseSign1 message.</returns>
    /// <exception cref="FormatException">The string is not canonical CIP-8, its checksum does not match or its prefix is unknown.</exception>
    public static CoseSign1 FromCip8Format(string cip8Message) => CoseMessageExtensions.FromCip8Format(cip8Message);
}
