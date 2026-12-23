using System.Runtime.CompilerServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Types.Cardano.Core;

[CborSerializable]
[CborUnion(typeof(AlonzoCompatibleBlock), typeof(BabbageBlock), typeof(ConwayBlock), typeof(ByronMainBlock), typeof(ByronEbBlock), typeof(DijkstraBlock))]
[Union]
public readonly partial struct Block : ICborType;

/// <summary>A block of Shelley, Allegra, Mary or Alonzo: those eras share one shape.</summary>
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
