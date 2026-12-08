using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Types.Cardano.Core;

/// <summary>Experimental until node 12.0: a Dijkstra block, wire era 8: <c>[header, [[* transaction], leios certificate / nil, peras certificate / nil]]</c>.</summary>
/// <remarks>The header is the existing <see cref="BlockHeader"/>. A header with twelve fields (the CDDL's) is neither of its two cases, so reading it throws <see cref="CborDecodeException"/> when the header is read; the block itself decodes lazily.</remarks>
[CborSerializable]
[CborList]
public readonly partial record struct DijkstraBlock : ICborType
{
    [CborOrder(0)] public partial BlockHeader Header { get; }
    [CborOrder(1)] public partial DijkstraBlockBody Body { get; }
}

/// <summary>Experimental until node 12.0: the body of a Dijkstra block, the transactions and the two optional certificates.</summary>
[CborSerializable]
[CborList]
public readonly partial record struct DijkstraBlockBody : ICborType
{
    [CborOrder(0)] public partial CborList<DijkstraBlockTransaction> Transactions { get; }
    [CborOrder(1), CborNullable] public partial LeiosCertificate? LeiosCertificate { get; }
    [CborOrder(2), CborNullable] public partial ReadOnlyMemory<byte>? PerasCertificate { get; }
}

/// <summary>Experimental until node 12.0: a transaction as a block holds it: <c>[body, witness set, auxiliary data / nil, valid]</c>, the flag last (not the submitted form of <see cref="DijkstraLegacyTransaction"/>).</summary>
[CborSerializable]
[CborList]
public readonly partial record struct DijkstraBlockTransaction : ICborType
{
    [CborOrder(0)] public partial DijkstraTransactionBody Body { get; }
    [CborOrder(1)] public partial DijkstraTransactionWitnessSet Witnesses { get; }
    [CborOrder(2), CborNullable] public partial AuxiliaryData? AuxiliaryData { get; }
    [CborOrder(3)] public partial bool IsValid { get; }
}

/// <summary>Experimental until node 12.0: a Leios certificate, the signers' bit field and a 48-byte signature.</summary>
[CborSerializable]
[CborList]
public readonly partial record struct LeiosCertificate : ICborType
{
    [CborOrder(0)] public partial ReadOnlyMemory<byte> Signers { get; }
    [CborOrder(1)] public partial ReadOnlyMemory<byte> Signature { get; }
}
