using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Header;

namespace Chrysalis.Codec.Types.Cardano.Core.Protocol;

/// <summary>
/// Represents the Cardano protocol parameters returned by the LocalStateQuery mini-protocol.
/// </summary>
/// <param name="MinFeeA">The linear fee coefficient (fee per byte of transaction size).</param>
/// <param name="MinFeeB">The constant fee component added to every transaction.</param>
/// <param name="MaxBlockBodySize">The maximum size of a block body in bytes.</param>
/// <param name="MaxTransactionSize">The maximum size of a transaction in bytes.</param>
/// <param name="MaxBlockHeaderSize">The maximum size of a block header in bytes.</param>
/// <param name="KeyDeposit">The deposit required to register a stake key in lovelace.</param>
/// <param name="PoolDeposit">The deposit required to register a stake pool in lovelace.</param>
/// <param name="MaximumEpoch">The maximum number of epochs a pool retirement can be scheduled in the future.</param>
/// <param name="DesiredNumberOfStakePools">The target number of stake pools (k parameter).</param>
/// <param name="PoolPledgeInfluence">The influence of pool pledge on rewards (a0 parameter).</param>
/// <param name="ExpansionRate">The monetary expansion rate (rho parameter).</param>
/// <param name="TreasuryGrowthRate">The treasury growth rate (tau parameter).</param>
/// <param name="ProtocolVersion">The current protocol version (major and minor).</param>
/// <param name="MinPoolCost">The minimum fixed cost a pool can charge per epoch in lovelace.</param>
/// <param name="AdaPerUTxOByte">The cost per byte of UTxO storage in lovelace.</param>
/// <param name="CostModelsForScriptLanguage">The cost models for Plutus script languages.</param>
/// <param name="ExecutionCosts">The prices for Plutus script execution units (memory and CPU steps).</param>
/// <param name="MaxTxExUnits">The maximum execution units allowed per transaction.</param>
/// <param name="MaxBlockExUnits">The maximum execution units allowed per block.</param>
/// <param name="MaxValueSize">The maximum size of a serialized multi-asset value in bytes.</param>
/// <param name="CollateralPercentage">The percentage of the transaction fee required as collateral.</param>
/// <param name="MaxCollateralInputs">The maximum number of collateral inputs allowed per transaction.</param>
/// <param name="PoolVotingThresholds">The voting thresholds for stake pool operator governance votes.</param>
/// <param name="DRepVotingThresholds">The voting thresholds for delegated representative governance votes.</param>
/// <param name="MinCommitteeSize">The minimum number of members required in the constitutional committee.</param>
/// <param name="CommitteeTermLimit">The maximum term length for constitutional committee members in epochs.</param>
/// <param name="GovernanceActionValidityPeriod">The number of epochs a governance action remains valid after submission.</param>
/// <param name="GovernanceActionDeposit">The deposit required to submit a governance action in lovelace.</param>
/// <param name="DRepDeposit">The deposit required to register as a delegated representative in lovelace.</param>
/// <param name="DRepInactivityPeriod">The number of epochs of inactivity after which a DRep is considered inactive.</param>
/// <param name="MinFeeRefScriptCostPerByte">The minimum fee per byte for reference scripts.</param>
/// <param name="MaxRefScriptSizePerBlock">Experimental, its form can change until mainnet enters the Dijkstra era: the maximum total size of reference scripts in one block, in bytes; read and not used by the fee engine or the builder checks.</param>
/// <param name="MaxRefScriptSizePerTx">Experimental, its form can change until mainnet enters the Dijkstra era: the maximum total size of reference scripts in one transaction, in bytes; read and not used by the fee engine or the builder checks.</param>
/// <param name="RefScriptCostStride">Experimental, its form can change until mainnet enters the Dijkstra era: the size in bytes of each step of the reference script fee tiers; read and not used by the fee engine or the builder checks.</param>
/// <param name="RefScriptCostMultiplier">Experimental, its form can change until mainnet enters the Dijkstra era: the factor by which the per-byte reference script fee grows from one step to the next; read and not used by the fee engine or the builder checks.</param>
/// <param name="MaxPledgeLeverage">Experimental, its form can change until mainnet enters the Dijkstra era: the limit on a pool's stake relative to its pledge. Null means no limit, or an era without the parameter.</param>
/// <param name="MinPoolMargin">Experimental, its form can change until mainnet enters the Dijkstra era: the minimum margin a stake pool may charge.</param>
/// <param name="LeiosAnnouncementPeriodLength">Experimental, its form can change until mainnet enters the Dijkstra era: the length of the Leios announcement period.</param>
/// <param name="LeiosVotePeriodLength">Experimental, its form can change until mainnet enters the Dijkstra era: the length of the Leios vote period.</param>
/// <param name="LeiosDiffusionPeriodLength">Experimental, its form can change until mainnet enters the Dijkstra era: the length of the Leios diffusion period.</param>
/// <param name="LeiosCommitteeSize">Experimental, its form can change until mainnet enters the Dijkstra era: the size of the Leios voting committee.</param>
/// <param name="LeiosQuorumStakeThreshold">Experimental, its form can change until mainnet enters the Dijkstra era: the fraction of stake that forms a Leios quorum.</param>
/// <param name="MaxEndorserBlockReferencesSize">Experimental, its form can change until mainnet enters the Dijkstra era: the maximum size in bytes of the references of an endorser block.</param>
/// <param name="MaxEndorserBlockTxsSize">Experimental, its form can change until mainnet enters the Dijkstra era: the maximum size in bytes of the transactions of an endorser block.</param>
/// <param name="MaxEndorserBlockExUnits">Experimental, its form can change until mainnet enters the Dijkstra era: the maximum execution units of an endorser block.</param>
/// <param name="MaxRefScriptSizePerEndorserBlock">Experimental, its form can change until mainnet enters the Dijkstra era: the maximum total size of reference scripts in one endorser block, in bytes.</param>
/// <param name="PerasMinCandidateBlockAge">Experimental, its form can change until mainnet enters the Dijkstra era: the minimum age of a Peras candidate block.</param>
/// <param name="PerasHealingFactor">Experimental, its form can change until mainnet enters the Dijkstra era: the Peras healing factor.</param>
/// <param name="PerasCertBoost">Experimental, its form can change until mainnet enters the Dijkstra era: the Peras certificate boost.</param>
/// <param name="PerasTargetCommitteeSize">Experimental, its form can change until mainnet enters the Dijkstra era: the target size of the Peras voting committee.</param>
/// <param name="PerasBootstrapRound">Experimental, its form can change until mainnet enters the Dijkstra era: the Peras bootstrap round as a list; an empty list means no round, one item is the round.</param>
/// <param name="PerasQuorumThresholdSafetyMargin">Experimental, its form can change until mainnet enters the Dijkstra era: the Peras quorum threshold safety margin.</param>
/// <param name="RefInputsCostPerMultiAssetByte">Experimental, its form can change until mainnet enters the Dijkstra era: the cost per byte of the multi-asset overhead of reference inputs; read and not used in any fee.</param>
/// <param name="RefInputsCostPerDatumByte">Experimental, its form can change until mainnet enters the Dijkstra era: the cost per datum byte of reference inputs; read and not used in any fee.</param>
[CborSerializable]
[CborList]
public partial record ProtocolParams(
    [CborOrder(0)] ulong? MinFeeA,
    [CborOrder(1)] ulong? MinFeeB,
    [CborOrder(2)] ulong? MaxBlockBodySize,
    [CborOrder(3)] ulong? MaxTransactionSize,
    [CborOrder(4)] ulong? MaxBlockHeaderSize,
    [CborOrder(5)] ulong? KeyDeposit,
    [CborOrder(6)] ulong? PoolDeposit,
    [CborOrder(7)] ulong? MaximumEpoch,
    [CborOrder(8)] ulong? DesiredNumberOfStakePools,
    [CborOrder(9)] CborRationalNumber? PoolPledgeInfluence,
    [CborOrder(10)] CborRationalNumber? ExpansionRate,
    [CborOrder(11)] CborRationalNumber? TreasuryGrowthRate,
    [CborOrder(14)] ProtocolVersion? ProtocolVersion,
    [CborOrder(16)] ulong? MinPoolCost,
    [CborOrder(17)] ulong? AdaPerUTxOByte,
    [CborOrder(18)] CostMdls? CostModelsForScriptLanguage,
    [CborOrder(19)] ExUnitPrices? ExecutionCosts,
    [CborOrder(20)] ExUnits? MaxTxExUnits,
    [CborOrder(21)] ExUnits? MaxBlockExUnits,
    [CborOrder(22)] ulong? MaxValueSize,
    [CborOrder(23)] ulong? CollateralPercentage,
    [CborOrder(24)] ulong? MaxCollateralInputs,
    [CborOrder(25)] PoolVotingThresholds? PoolVotingThresholds,
    [CborOrder(26)] DRepVotingThresholds? DRepVotingThresholds,
    [CborOrder(27)] ulong? MinCommitteeSize,
    [CborOrder(28)] ulong? CommitteeTermLimit,
    [CborOrder(29)] ulong? GovernanceActionValidityPeriod,
    [CborOrder(30)] ulong? GovernanceActionDeposit,
    [CborOrder(31)] ulong? DRepDeposit,
    [CborOrder(32)] ulong? DRepInactivityPeriod,
    [CborOrder(33)] CborRationalNumber? MinFeeRefScriptCostPerByte,
    [CborOrder(34)] ulong? MaxRefScriptSizePerBlock = null,
    [CborOrder(35)] ulong? MaxRefScriptSizePerTx = null,
    [CborOrder(36)] ulong? RefScriptCostStride = null,
    [CborOrder(37)] CborRationalNumber? RefScriptCostMultiplier = null,
    [CborOrder(38)] CborRationalNumber? MaxPledgeLeverage = null,
    [CborOrder(39)] CborRationalNumber? MinPoolMargin = null,
    [CborOrder(40)] ulong? LeiosAnnouncementPeriodLength = null,
    [CborOrder(41)] ulong? LeiosVotePeriodLength = null,
    [CborOrder(42)] ulong? LeiosDiffusionPeriodLength = null,
    [CborOrder(43)] ulong? LeiosCommitteeSize = null,
    [CborOrder(44)] CborRationalNumber? LeiosQuorumStakeThreshold = null,
    [CborOrder(45)] ulong? MaxEndorserBlockReferencesSize = null,
    [CborOrder(46)] ulong? MaxEndorserBlockTxsSize = null,
    [CborOrder(47)] ExUnits? MaxEndorserBlockExUnits = null,
    [CborOrder(48)] ulong? MaxRefScriptSizePerEndorserBlock = null,
    [CborOrder(49)] ulong? PerasMinCandidateBlockAge = null,
    [CborOrder(50)] CborRationalNumber? PerasHealingFactor = null,
    [CborOrder(51)] ulong? PerasCertBoost = null,
    [CborOrder(52)] ulong? PerasTargetCommitteeSize = null,
    [CborOrder(53)] CborList<ulong>? PerasBootstrapRound = null,
    [CborOrder(54)] CborRationalNumber? PerasQuorumThresholdSafetyMargin = null,
    [CborOrder(55)] ulong? RefInputsCostPerMultiAssetByte = null,
    [CborOrder(56)] ulong? RefInputsCostPerDatumByte = null
) : CborRecord;
