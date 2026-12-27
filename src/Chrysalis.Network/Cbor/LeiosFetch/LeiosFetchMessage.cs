using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;
using Chrysalis.Network.Cbor.Common;

namespace Chrysalis.Network.Cbor.LeiosFetch;

/// <summary>
/// Base type for the CBOR messages of the Leios fetch mini-protocol (N2N 16 and later). A point names an endorser block:
/// the slot of the block that announced it and the announced hash.
/// </summary>
[CborSerializable]
[CborUnion]
public closed partial record LeiosFetchMessage : CborRecord;

/// <summary>
/// Client request for an endorser block (MsgLeiosBlockRequest).
/// </summary>
/// <param name="Idx">The CBOR message index identifier (always 1 for this message type).</param>
/// <param name="Point">The endorser block to fetch.</param>
[CborSerializable]
[CborList]
[CborIndex(1)]
public partial record LeiosBlockRequest(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] Point Point
) : LeiosFetchMessage;

/// <summary>
/// Server answer to a <see cref="LeiosBlockRequest"/> (MsgLeiosBlock).
/// </summary>
/// <param name="Idx">The CBOR message index identifier (always 2 for this message type).</param>
/// <param name="Block">The CBOR-encoded <see cref="EndorserBlock"/>.</param>
[CborSerializable]
[CborList]
[CborIndex(2)]
public partial record LeiosBlock(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] CborEncodedValue Block
) : LeiosFetchMessage;

/// <summary>
/// Client request for transactions of an endorser block (MsgLeiosBlockTxsRequest).
/// </summary>
/// <param name="Idx">The CBOR message index identifier (always 3 for this message type).</param>
/// <param name="Point">The endorser block that references the transactions.</param>
/// <param name="Offsets">The transactions asked for: each key names a run of 64 references, each value is 8 bytes with one bit a reference, the first reference in the highest bit.</param>
[CborSerializable]
[CborList]
[CborIndex(3)]
public partial record LeiosTransactionsRequest(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] Point Point,
    [CborOrder(2), CborDefinite] Dictionary<int, ReadOnlyMemory<byte>> Offsets
) : LeiosFetchMessage;

/// <summary>
/// Server answer to a <see cref="LeiosTransactionsRequest"/> (MsgLeiosBlockTxs).
/// </summary>
/// <param name="Idx">The CBOR message index identifier (always 4 for this message type).</param>
/// <param name="Transactions">The transactions asked for, in the order of the references, each a CBOR-encoded <see cref="Codec.Types.Cardano.Core.DijkstraBlockTransaction"/>.</param>
[CborSerializable]
[CborList]
[CborIndex(4)]
public partial record LeiosTransactions(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] List<CborEncodedValue> Transactions
) : LeiosFetchMessage;

/// <summary>An endorser block: the hash of each transaction it references, in order, with the transaction's size in bytes.</summary>
[CborSerializable]
public readonly partial record struct EndorserBlock : ICborType
{
    /// <summary>Each referenced transaction's hash with its size in bytes, in the endorser block's order.</summary>
    public partial CborMap<Hash32, ulong> References { get; }
}
