using System.Runtime.CompilerServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;

namespace Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

[CborSerializable]
[CborUnion(typeof(PostAlonzoTransactionWitnessSet), typeof(AlonzoTransactionWitnessSet), typeof(DijkstraTransactionWitnessSet))]
[Union]
public readonly partial struct TransactionWitnessSet : ICborType;

[CborSerializable]
[CborMap]
public readonly partial record struct PostAlonzoTransactionWitnessSet : ICborType
{
    [CborProperty(0)] public partial CborList<VKeyWitness>? VKeyWitnesses { get; }
    [CborProperty(1)] public partial CborList<NativeScript>? NativeScripts { get; }
    [CborProperty(2)] public partial CborList<BootstrapWitness>? BootstrapWitnesses { get; }
    [CborProperty(3)] public partial CborList<ReadOnlyMemory<byte>>? PlutusV1Scripts { get; }
    [CborProperty(4)] public partial CborList<PlutusData>? PlutusDataSet { get; }
    [CborProperty(5)] public partial Redeemers? Redeemers { get; }
    [CborProperty(6)] public partial CborList<ReadOnlyMemory<byte>>? PlutusV2Scripts { get; }
    [CborProperty(7)] public partial CborList<ReadOnlyMemory<byte>>? PlutusV3Scripts { get; }
}

[CborSerializable]
[CborMap]
public readonly partial record struct AlonzoTransactionWitnessSet : ICborType
{
    [CborProperty(0)] public partial CborList<VKeyWitness>? VKeyWitnesses { get; }
    [CborProperty(1)] public partial CborList<NativeScript>? NativeScripts { get; }
    [CborProperty(2)] public partial CborList<BootstrapWitness>? BootstrapWitnesses { get; }
    [CborProperty(3)] public partial CborList<ReadOnlyMemory<byte>>? PlutusV1Scripts { get; }
    [CborProperty(4)] public partial CborList<PlutusData>? PlutusDataSet { get; }
    [CborProperty(5)] public partial Redeemers? Redeemers { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: the witness set of a Dijkstra transaction, keys 0 to 8 (8 holds the Plutus V4 scripts).</summary>
[CborSerializable]
[CborMap]
public readonly partial record struct DijkstraTransactionWitnessSet : ICborType
{
    [CborProperty(0)] public partial CborList<VKeyWitness>? VKeyWitnesses { get; }
    [CborProperty(1)] public partial CborList<NativeScript>? NativeScripts { get; }
    [CborProperty(2)] public partial CborList<BootstrapWitness>? BootstrapWitnesses { get; }
    [CborProperty(3)] public partial CborList<ReadOnlyMemory<byte>>? PlutusV1Scripts { get; }
    [CborProperty(4)] public partial CborList<PlutusData>? PlutusDataSet { get; }
    [CborProperty(5)] public partial Redeemers? Redeemers { get; }
    [CborProperty(6)] public partial CborList<ReadOnlyMemory<byte>>? PlutusV2Scripts { get; }
    [CborProperty(7)] public partial CborList<ReadOnlyMemory<byte>>? PlutusV3Scripts { get; }
    [CborProperty(8)] public partial CborList<ReadOnlyMemory<byte>>? PlutusV4Scripts { get; }
}
