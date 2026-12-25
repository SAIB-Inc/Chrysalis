using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Header;

namespace Chrysalis.Codec.Types.Cardano.Core.Protocol;

[CborSerializable]
[CborUnion]
public readonly partial union ProtocolParamUpdate(ConwayProtocolParamUpdate, BabbageProtocolParamUpdate, DijkstraProtocolParamUpdate) : ICborType;

[CborSerializable]
[CborMap]
public readonly partial record struct ConwayProtocolParamUpdate : ICborType
{
    [CborProperty(0)] public partial ulong? MinFeeA { get; }
    [CborProperty(1)] public partial ulong? MinFeeB { get; }
    [CborProperty(2)] public partial ulong? MaxBlockBodySize { get; }
    [CborProperty(3)] public partial ulong? MaxTransactionSize { get; }
    [CborProperty(4)] public partial ulong? MaxBlockHeaderSize { get; }
    [CborProperty(5)] public partial ulong? KeyDeposit { get; }
    [CborProperty(6)] public partial ulong? PoolDeposit { get; }
    [CborProperty(7)] public partial ulong? MaxEpoch { get; }
    [CborProperty(8)] public partial ulong? NOpt { get; }
    [CborProperty(9)] public partial CborRationalNumber? PoolPledgeInfluence { get; }
    [CborProperty(10)] public partial CborRationalNumber? ExpansionRate { get; }
    [CborProperty(11)] public partial CborRationalNumber? TreasuryGrowthRate { get; }
    [CborProperty(16)] public partial ulong? MinPoolCost { get; }
    [CborProperty(17)] public partial ulong? AdaPerUtxoByte { get; }
    [CborProperty(18)] public partial CostMdls? CostModels { get; }
    [CborProperty(19)] public partial ExUnitPrices? ExecutionCosts { get; }
    [CborProperty(20)] public partial ExUnits? MaxTxExUnits { get; }
    [CborProperty(21)] public partial ExUnits? MaxBlockExUnits { get; }
    [CborProperty(22)] public partial ulong? MaxValueSize { get; }
    [CborProperty(23)] public partial ulong? CollateralPercentage { get; }
    [CborProperty(24)] public partial ulong? MaxCollateralInputs { get; }
    [CborProperty(25)] public partial PoolVotingThresholds? PoolVotingThresholds { get; }
    [CborProperty(26)] public partial DRepVotingThresholds? DRepVotingThresholds { get; }
    [CborProperty(27)] public partial ulong? MinCommitteeSize { get; }
    [CborProperty(28)] public partial ulong? CommitteeTermLimit { get; }
    [CborProperty(29)] public partial ulong? GovActionLifetime { get; }
    [CborProperty(30)] public partial ulong? GovActionDeposit { get; }
    [CborProperty(31)] public partial ulong? DRepDeposit { get; }
    [CborProperty(32)] public partial ulong? DRepInactivityPeriod { get; }
    [CborProperty(33)] public partial CborRationalNumber? MinFeeRefScriptCostPerByte { get; }
}

[CborSerializable]
[CborMap]
public readonly partial record struct BabbageProtocolParamUpdate : ICborType
{
    [CborProperty(0)] public partial ulong? MinFeeA { get; }
    [CborProperty(1)] public partial ulong? MinFeeB { get; }
    [CborProperty(2)] public partial ulong? MaxBlockBodySize { get; }
    [CborProperty(3)] public partial ulong? MaxTransactionSize { get; }
    [CborProperty(4)] public partial ulong? MaxBlockHeaderSize { get; }
    [CborProperty(5)] public partial ulong? KeyDeposit { get; }
    [CborProperty(6)] public partial ulong? PoolDeposit { get; }
    [CborProperty(7)] public partial ulong? MaxEpoch { get; }
    [CborProperty(8)] public partial ulong? NOpt { get; }
    [CborProperty(9)] public partial CborRationalNumber? PoolPledgeInfluence { get; }
    [CborProperty(10)] public partial CborRationalNumber? ExpansionRate { get; }
    [CborProperty(11)] public partial CborRationalNumber? TreasuryGrowthRate { get; }
    /// <summary>Key 12, the decentralisation parameter (a unit interval), in an update of the eras before Babbage.</summary>
    [CborProperty(12)] public partial CborRationalNumber? DecentralisationParam { get; }
    /// <summary>Key 13, the extra entropy (a nonce), in an update of the eras before Babbage.</summary>
    [CborProperty(13)] public partial Nonce? ExtraEntropy { get; }
    [CborProperty(14)] public partial ProtocolVersion? ProtocolVersion { get; }
    /// <summary>Key 15, the minimum UTxO value in lovelace, in an update of the eras before Alonzo.</summary>
    [CborProperty(15)] public partial ulong? MinUtxoValue { get; }
    [CborProperty(16)] public partial ulong? MinPoolCost { get; }
    [CborProperty(17)] public partial ulong? AdaPerUtxoByte { get; }
    [CborProperty(18)] public partial CostMdls? CostModels { get; }
    [CborProperty(19)] public partial ExUnitPrices? ExecutionCosts { get; }
    [CborProperty(20)] public partial ExUnits? MaxTxExUnits { get; }
    [CborProperty(21)] public partial ExUnits? MaxBlockExUnits { get; }
    [CborProperty(22)] public partial ulong? MaxValueSize { get; }
    [CborProperty(23)] public partial ulong? CollateralPercentage { get; }
    [CborProperty(24)] public partial ulong? MaxCollateralInputs { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: a protocol parameter update read as Dijkstra, Conway's keys and keys 34 to 56.</summary>
[CborSerializable]
[CborMap]
public readonly partial record struct DijkstraProtocolParamUpdate : ICborType
{
    [CborProperty(0)] public partial ulong? MinFeeA { get; }
    [CborProperty(1)] public partial ulong? MinFeeB { get; }
    [CborProperty(2)] public partial ulong? MaxBlockBodySize { get; }
    [CborProperty(3)] public partial ulong? MaxTransactionSize { get; }
    [CborProperty(4)] public partial ulong? MaxBlockHeaderSize { get; }
    [CborProperty(5)] public partial ulong? KeyDeposit { get; }
    [CborProperty(6)] public partial ulong? PoolDeposit { get; }
    [CborProperty(7)] public partial ulong? MaxEpoch { get; }
    [CborProperty(8)] public partial ulong? NOpt { get; }
    [CborProperty(9)] public partial CborRationalNumber? PoolPledgeInfluence { get; }
    [CborProperty(10)] public partial CborRationalNumber? ExpansionRate { get; }
    [CborProperty(11)] public partial CborRationalNumber? TreasuryGrowthRate { get; }
    [CborProperty(16)] public partial ulong? MinPoolCost { get; }
    [CborProperty(17)] public partial ulong? AdaPerUtxoByte { get; }
    [CborProperty(18)] public partial CostMdls? CostModels { get; }
    [CborProperty(19)] public partial ExUnitPrices? ExecutionCosts { get; }
    [CborProperty(20)] public partial ExUnits? MaxTxExUnits { get; }
    [CborProperty(21)] public partial ExUnits? MaxBlockExUnits { get; }
    [CborProperty(22)] public partial ulong? MaxValueSize { get; }
    [CborProperty(23)] public partial ulong? CollateralPercentage { get; }
    [CborProperty(24)] public partial ulong? MaxCollateralInputs { get; }
    [CborProperty(25)] public partial PoolVotingThresholds? PoolVotingThresholds { get; }
    [CborProperty(26)] public partial DRepVotingThresholds? DRepVotingThresholds { get; }
    [CborProperty(27)] public partial ulong? MinCommitteeSize { get; }
    [CborProperty(28)] public partial ulong? CommitteeTermLimit { get; }
    [CborProperty(29)] public partial ulong? GovActionLifetime { get; }
    [CborProperty(30)] public partial ulong? GovActionDeposit { get; }
    [CborProperty(31)] public partial ulong? DRepDeposit { get; }
    [CborProperty(32)] public partial ulong? DRepInactivityPeriod { get; }
    [CborProperty(33)] public partial CborRationalNumber? MinFeeRefScriptCostPerByte { get; }
    [CborProperty(34)] public partial ulong? MaxRefScriptSizePerBlock { get; }
    [CborProperty(35)] public partial ulong? MaxRefScriptSizePerTx { get; }
    [CborProperty(36)] public partial ulong? RefScriptCostStride { get; }
    [CborProperty(37)] public partial CborRationalNumber? RefScriptCostMultiplier { get; }
    [CborProperty(38)] public partial CborRationalNumber? MaxPledgeLeverage { get; }
    [CborProperty(39)] public partial CborRationalNumber? MinPoolMargin { get; }
    [CborProperty(40)] public partial ulong? LeiosAnnouncementPeriodLength { get; }
    [CborProperty(41)] public partial ulong? LeiosVotePeriodLength { get; }
    [CborProperty(42)] public partial ulong? LeiosDiffusionPeriodLength { get; }
    [CborProperty(43)] public partial ulong? LeiosCommitteeSize { get; }
    [CborProperty(44)] public partial CborRationalNumber? LeiosQuorumStakeThreshold { get; }
    [CborProperty(45)] public partial ulong? MaxEndorserBlockReferencesSize { get; }
    [CborProperty(46)] public partial ulong? MaxEndorserBlockTxsSize { get; }
    [CborProperty(47)] public partial ExUnits? MaxEndorserBlockExUnits { get; }
    [CborProperty(48)] public partial ulong? MaxRefScriptSizePerEndorserBlock { get; }
    [CborProperty(49)] public partial ulong? PerasMinCandidateBlockAge { get; }
    [CborProperty(50)] public partial CborRationalNumber? PerasHealingFactor { get; }
    [CborProperty(51)] public partial ulong? PerasCertBoost { get; }
    [CborProperty(52)] public partial ulong? PerasTargetCommitteeSize { get; }
    [CborProperty(53)] public partial ulong? PerasBootstrapRound { get; }
    [CborProperty(54)] public partial CborRationalNumber? PerasQuorumThresholdSafetyMargin { get; }
    [CborProperty(55)] public partial ulong? RefInputsCostPerMultiAssetByte { get; }
    [CborProperty(56)] public partial ulong? RefInputsCostPerDatumByte { get; }

    /// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: true when this update clears the pledge-leverage limit (key 38 is present and nil).</summary>
    public bool ClearsMaxPledgeLeverage => ProtocolUpdateWire.IsNil(Raw, 38);

    /// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: true when this update clears the Peras bootstrap round (key 53 is present and nil).</summary>
    public bool ClearsPerasBootstrapRound => ProtocolUpdateWire.IsNil(Raw, 53);
}

[CborSerializable]
public partial record ProposedProtocolParameterUpdates(Dictionary<Hash28, ProtocolParamUpdate> Value) : CborRecord;
