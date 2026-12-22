using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Network.Cbor.Common;

namespace Chrysalis.Network.Cbor.ChainSync;

/// <summary>
/// The node-to-node (N2N) <c>MsgRollForward</c> payload: a CBOR array <c>[era, header]</c>. The header
/// shape is era-dependent — Byron (era 0) nests its tag-24 header one level deeper inside a bare array
/// (<c>[[subTag, size], #6.24(header)]</c>), whereas Shelley-and-later (era ≥ 1) carry the tag-24 header
/// directly (<c>#6.24(header)</c>). <see cref="Header"/> keeps that item as raw CBOR, so RollForward of
/// every supported era deserializes lazily. Unknown tags throw <see cref="UnknownEraException"/>; <see cref="ReadUnknownEra"/>
/// explicitly receives an unprocessed envelope. The lazy reader leaves <see cref="ICborType.Raw"/>
/// populated with the full <c>[era, header]</c> bytes. Consumers extract the chain point by routing
/// <see cref="ICborType.Raw"/> through <see cref="ChainSyncHeader.Decode"/>.
/// </summary>
[CborSerializable]
[CborList]
public readonly partial record struct N2NBlockHeader : ICborType
{
    internal const ulong MaxSupportedEraTag = 7;

    /// <summary>The era identifier (0 = Byron, 1 = Shelley, … 6 = Conway, 7 = Dijkstra).</summary>
    [CborOrder(0)] public partial int EraTag { get; }

    /// <summary>
    /// The era-shaped header element as raw CBOR: the nested Byron container for era 0, or the
    /// tag-24-wrapped header for Shelley-and-later.
    /// </summary>
    [CborOrder(1)] public partial CborAny Header { get; }

    /// <summary>Reads a header with caller-supplied context for an unknown-era error.</summary>
    public static N2NBlockHeader Read(ReadOnlyMemory<byte> data, (ulong Slot, ReadOnlyMemory<byte> Hash) point) =>
        UnknownEra.ReadAtPoint<N2NBlockHeader>(data, point);

    /// <summary>Explicitly receives an unsupported header as unprocessed wire bytes.</summary>
    public static UnknownEra ReadUnknownEra(ReadOnlyMemory<byte> data,
        (ulong Slot, ReadOnlyMemory<byte> Hash)? point = null) =>
        UnknownEra.Read(data, EraEnvelope.Header, MaxSupportedEraTag, point);
}

/// <summary>Validates the wire era before a lazy header can be reported as decoded.</summary>
public readonly record struct N2NBlockHeaderValidator : ICborValidator<N2NBlockHeader>
{
    /// <inheritdoc />
    public bool Validate(N2NBlockHeader input) => UnknownEra.Validate(input, EraEnvelope.Header, N2NBlockHeader.MaxSupportedEraTag);
}

/// <summary>
/// Node-to-node (N2N) <c>MsgRollForward</c> — chain-sync index 2, carrying an <c>[era, header]</c>
/// payload (<see cref="N2NBlockHeader"/>). It is the only chain-sync next-response that differs from
/// node-to-client; Await/RollBackward are shared. The <see cref="MessageNextResponse"/> structural
/// probe routes index-2 RollForwards by payload shape: an array selects this N2N member (both Byron
/// and Shelley N2N payloads are arrays), a tag-24 byte string selects <see cref="N2CMessageRollForward"/>.
/// </summary>
[CborSerializable]
[CborList]
[CborIndex(2)]
public partial record N2NMessageRollForward(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] N2NBlockHeader Payload,
    [CborOrder(2)] Tip Tip
) : MessageNextResponse;
