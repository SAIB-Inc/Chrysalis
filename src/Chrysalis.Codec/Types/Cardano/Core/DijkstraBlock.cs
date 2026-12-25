using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Types.Cardano.Core;

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: a Dijkstra block, wire era 8: <c>[header, [[* transaction], leios certificate / nil, peras certificate / nil]]</c>.</summary>
/// <remarks>The header is <see cref="BlockHeader"/>: the twelve-field header body that node 12.0.0 writes reads as <see cref="DijkstraHeaderBody"/>, and the ten-field one that node 11.2.1 wrote as <see cref="BabbageHeaderBody"/>.</remarks>
[CborSerializable]
[CborList]
public readonly partial record struct DijkstraBlock : ICborType
{
    [CborOrder(0)] public partial BlockHeader Header { get; }
    [CborOrder(1)] public partial DijkstraBlockBody Body { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: the body of a Dijkstra block, the transactions and the two optional certificates.</summary>
[CborSerializable]
[CborList]
public readonly partial record struct DijkstraBlockBody : ICborType
{
    [CborOrder(0)] public partial CborList<DijkstraBlockTransaction> Transactions { get; }
    [CborOrder(1), CborNullable] public partial LeiosCertificate? LeiosCertificate { get; }
    [CborOrder(2), CborNullable] public partial ReadOnlyMemory<byte>? PerasCertificate { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: a transaction as a block holds it: <c>[body, witness set, auxiliary data / nil, valid]</c>, the flag last (not the submitted form of <see cref="DijkstraLegacyTransaction"/>).</summary>
[CborSerializable]
[CborList]
public readonly partial record struct DijkstraBlockTransaction : ICborType
{
    [CborOrder(0)] public partial DijkstraTransactionBody Body { get; }
    [CborOrder(1)] public partial DijkstraTransactionWitnessSet Witnesses { get; }
    [CborOrder(2), CborNullable] public partial AuxiliaryData? AuxiliaryData { get; }
    [CborOrder(3)] public partial bool IsValid { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: a Leios certificate, the signers' bit field and a 48-byte signature.</summary>
[CborSerializable]
[CborList]
public readonly partial record struct LeiosCertificate : ICborType
{
    [CborOrder(0)] public partial ReadOnlyMemory<byte> Signers { get; }
    [CborOrder(1)] public partial ReadOnlyMemory<byte> Signature { get; }
}
