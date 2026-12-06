using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;

namespace Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

[CborSerializable]
[CborUnion]
public readonly partial union TransactionWitnessSet(PostAlonzoTransactionWitnessSet, AlonzoTransactionWitnessSet) : ICborType;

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
