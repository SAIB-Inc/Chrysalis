using System.Buffers;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Wallet.CIPs.CIP8.Models;

/// <summary>
/// COSE Sig_structure of a COSE_Sign1 message: the bytes that are signed.
/// See RFC 8152 Section 4.4.
/// </summary>
public sealed record SigStructure(byte[] BodyProtected, byte[] ExternalAad, byte[] Payload)
{
    /// <summary>
    /// Serializes the SigStructure to the CBOR array <c>["Signature1", protected, external_aad, payload]</c>.
    /// </summary>
    public byte[] ToCbor()
    {
        ArrayBufferWriter<byte> output = new();
        CborWriter writer = new(output);
        writer.WriteBeginArray(4);
        writer.WriteString("Signature1");
        writer.WriteByteString(BodyProtected);
        writer.WriteByteString(ExternalAad);
        writer.WriteByteString(Payload);
        writer.WriteEndArray(4);
        return output.WrittenSpan.ToArray();
    }
}
