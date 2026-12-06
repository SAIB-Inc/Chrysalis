using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;

namespace Chrysalis.Codec.Types.Cardano.Core.Transaction;

[CborSerializable]
[CborUnion]
public readonly partial union TransactionBody(ConwayTransactionBody, BabbageTransactionBody, AlonzoTransactionBody, ByronTx) : ICborType;

[CborSerializable]
[CborMap]
public readonly partial record struct ConwayTransactionBody : ICborType
{
    [CborProperty(0)] public partial CborList<TransactionInput> Inputs { get; }
    [CborProperty(1)] public partial CborList<TransactionOutput> Outputs { get; }
    [CborProperty(2)] public partial ulong Fee { get; }
    [CborProperty(3)] public partial ulong? TimeToLive { get; }
    [CborProperty(4)] public partial CborList<Certificate>? Certificates { get; }
    [CborProperty(5)] public partial Withdrawals? Withdrawals { get; }
    [CborProperty(7)] public partial ReadOnlyMemory<byte>? AuxiliaryDataHash { get; }
    [CborProperty(8)] public partial ulong? ValidityIntervalStart { get; }
    [CborProperty(9)] public partial MultiAssetMint? Mint { get; }
    [CborProperty(11)] public partial ReadOnlyMemory<byte>? ScriptDataHash { get; }
    [CborProperty(13)] public partial CborList<TransactionInput>? Collateral { get; }
    [CborProperty(14)] public partial CborList<ReadOnlyMemory<byte>>? RequiredSigners { get; }
    [CborProperty(15)] public partial int? NetworkId { get; }
    [CborProperty(16)] public partial TransactionOutput? CollateralReturn { get; }
    [CborProperty(17)] public partial ulong? TotalCollateral { get; }
    [CborProperty(18)] public partial CborList<TransactionInput>? ReferenceInputs { get; }
    [CborProperty(19)] public partial VotingProcedures? VotingProcedures { get; }
    [CborProperty(20)] public partial CborList<ProposalProcedure>? ProposalProcedures { get; }
    [CborProperty(21)] public partial ulong? TreasuryValue { get; }
    [CborProperty(22)] public partial ulong? Donation { get; }
}

[CborSerializable]
[CborMap]
public readonly partial record struct BabbageTransactionBody : ICborType
{
    [CborProperty(0)] public partial CborList<TransactionInput> Inputs { get; }
    [CborProperty(1)] public partial CborList<TransactionOutput> Outputs { get; }
    [CborProperty(2)] public partial ulong Fee { get; }
    [CborProperty(3)] public partial ulong? TimeToLive { get; }
    [CborProperty(4)] public partial CborList<Certificate>? Certificates { get; }
    [CborProperty(5)] public partial Withdrawals? Withdrawals { get; }
    [CborProperty(6)] public partial Update? Update { get; }
    [CborProperty(7)] public partial ReadOnlyMemory<byte>? AuxiliaryDataHash { get; }
    [CborProperty(8)] public partial ulong? ValidityIntervalStart { get; }
    [CborProperty(9)] public partial MultiAssetMint? Mint { get; }
    [CborProperty(11)] public partial ReadOnlyMemory<byte>? ScriptDataHash { get; }
    [CborProperty(13)] public partial CborList<TransactionInput>? Collateral { get; }
    [CborProperty(14)] public partial CborList<ReadOnlyMemory<byte>>? RequiredSigners { get; }
    [CborProperty(15)] public partial int? NetworkId { get; }
    [CborProperty(16)] public partial TransactionOutput? CollateralReturn { get; }
    [CborProperty(17)] public partial ulong? TotalCollateral { get; }
    [CborProperty(18)] public partial CborList<TransactionInput>? ReferenceInputs { get; }
}

[CborSerializable]
[CborMap]
public readonly partial record struct AlonzoTransactionBody : ICborType
{
    [CborProperty(0)] public partial CborList<TransactionInput> Inputs { get; }
    [CborProperty(1)] public partial CborList<TransactionOutput> Outputs { get; }
    [CborProperty(2)] public partial ulong Fee { get; }
    [CborProperty(3)] public partial ulong? TimeToLive { get; }
    [CborProperty(4)] public partial CborList<Certificate>? Certificates { get; }
    [CborProperty(5)] public partial Withdrawals? Withdrawals { get; }
    [CborProperty(6)] public partial Update? Update { get; }
    [CborProperty(7)] public partial ReadOnlyMemory<byte>? AuxiliaryDataHash { get; }
    [CborProperty(8)] public partial ulong? ValidityIntervalStart { get; }
    [CborProperty(9)] public partial MultiAssetMint? Mint { get; }
    [CborProperty(11)] public partial ReadOnlyMemory<byte>? ScriptDataHash { get; }
    [CborProperty(13)] public partial CborList<TransactionInput>? Collateral { get; }
    [CborProperty(14)] public partial CborList<ReadOnlyMemory<byte>>? RequiredSigners { get; }
    [CborProperty(15)] public partial int? NetworkId { get; }
}
