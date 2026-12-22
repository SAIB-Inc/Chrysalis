using System.Buffers;
using System.Text;
using Chrysalis.Codec.Types;
using Chrysalis.Wallet.CIPs.CIP8.Models;
using Chrysalis.Wallet.Models.Addresses;
using Chrysalis.Wallet.Models.Keys;
using Chrysalis.Wallet.Utils;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Wallet.CIPs.CIP8.Builders;

/// <summary>
/// Builder for constructing COSE_Sign1 messages.
/// </summary>
public class CoseSign1Builder
{
    private byte[] _payload = [];
    private byte[]? _externalAad;
    private bool _isPayloadExternal;
    private bool _hashPayload;
    private Address? _address;

    /// <summary>Sets the payload as raw bytes.</summary>
    public CoseSign1Builder WithPayload(byte[] payload)
    {
        _payload = payload ?? throw new ArgumentNullException(nameof(payload));
        return this;
    }

    /// <summary>Sets the payload as a UTF-8 string.</summary>
    public CoseSign1Builder WithPayload(string payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        _payload = Encoding.UTF8.GetBytes(payload);
        return this;
    }

    /// <summary>Enables Blake2b-224 hashing of the payload before signing.</summary>
    public CoseSign1Builder HashPayload()
    {
        _hashPayload = true;
        return this;
    }

    /// <summary>Sets the external additional authenticated data.</summary>
    public CoseSign1Builder WithExternalAad(byte[] externalAad)
    {
        _externalAad = externalAad ?? throw new ArgumentNullException(nameof(externalAad));
        return this;
    }

    /// <summary>Sets the address to include in protected headers.</summary>
    public CoseSign1Builder WithAddress(Address address)
    {
        ArgumentNullException.ThrowIfNull(address);
        _address = address;
        return this;
    }

    /// <summary>Accepts only EdDSA (-8), the algorithm every message is signed with; any other value throws.</summary>
    public CoseSign1Builder WithAlgorithm(int algorithmId = AlgorithmId.EdDSA)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(algorithmId, AlgorithmId.EdDSA);
        return this;
    }

    /// <summary>Marks the payload as detached (external).</summary>
    public CoseSign1Builder WithDetachedPayload()
    {
        _isPayloadExternal = true;
        return this;
    }

    /// <summary>Builds the COSE_Sign1 message using the provided signing key.</summary>
    public CoseSign1 Build(PrivateKey signingKey)
    {
        ArgumentNullException.ThrowIfNull(signingKey);

        byte[] payload = _hashPayload ? HashUtil.Blake2b224(_payload) : _payload;

        ArrayBufferWriter<byte> output = new();
        CborWriter protectedWriter = new(output);
        int mapSize = _address != null ? 2 : 1;
        protectedWriter.WriteBeginMap(mapSize);

        protectedWriter.WriteInt32(HeaderLabels.Algorithm);
        protectedWriter.WriteInt32(AlgorithmId.EdDSA);

        if (_address != null)
        {
            protectedWriter.WriteString(HeaderLabels.Address);
            protectedWriter.WriteByteString(_address.BytesNoCopy);
        }

        protectedWriter.WriteEndMap(mapSize);
        byte[] protectedHeaderBytes = output.WrittenSpan.ToArray();

        CborMap unprotectedHeaders = CborMap.Create([new(CborString.Create(HeaderLabels.Hashed), CborBool.Create(_hashPayload))]);

        SigStructure sigStructure = new(
            Context: SigContext.Signature1,
            BodyProtected: protectedHeaderBytes,
            SignProtected: [],
            ExternalAad: _externalAad ?? [],
            Payload: payload
        );

        byte[] sigBytes = sigStructure.ToCbor();
        byte[] signature = signingKey.Sign(sigBytes);

        return new CoseSign1(
            ProtectedHeaders: protectedHeaderBytes,
            UnprotectedHeaders: unprotectedHeaders,
            Payload: _isPayloadExternal ? null : payload,
            Signature: signature
        );
    }
}
