using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Types.Cardano.Core;

[CborSerializable]
[CborUnion]
public readonly partial union Block(AlonzoCompatibleBlock, BabbageBlock, ConwayBlock, ByronMainBlock, ByronEbBlock, DijkstraBlock) : ICborType;

[CborSerializable]
[CborList]
public readonly partial record struct AlonzoCompatibleBlock : ICborType
{
    [CborOrder(0)] public partial BlockHeader Header { get; }
    [CborOrder(1)] public partial CborList<AlonzoTransactionBody> TransactionBodies { get; }
    [CborOrder(2)] public partial CborList<PostAlonzoTransactionWitnessSet> TransactionWitnessSets { get; }
    [CborOrder(3)] public partial AuxiliaryDataSet AuxiliaryDataSet { get; }
    [CborOrder(4)] public partial CborList<int>? InvalidTransactions { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct BabbageBlock : ICborType
{
    [CborOrder(0)] public partial BlockHeader Header { get; }
    [CborOrder(1)] public partial CborList<BabbageTransactionBody> TransactionBodies { get; }
    [CborOrder(2)] public partial CborList<PostAlonzoTransactionWitnessSet> TransactionWitnessSets { get; }
    [CborOrder(3)] public partial AuxiliaryDataSet AuxiliaryDataSet { get; }
    [CborOrder(4)] public partial CborList<int>? InvalidTransactions { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct ConwayBlock : ICborType
{
    [CborOrder(0)] public partial BlockHeader Header { get; }
    [CborOrder(1)] public partial CborList<ConwayTransactionBody> TransactionBodies { get; }
    [CborOrder(2)] public partial CborList<PostAlonzoTransactionWitnessSet> TransactionWitnessSets { get; }
    [CborOrder(3)] public partial AuxiliaryDataSet AuxiliaryDataSet { get; }
    [CborOrder(4)] public partial CborList<int>? InvalidTransactions { get; }
}
