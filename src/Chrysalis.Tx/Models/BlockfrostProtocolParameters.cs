using System.Text.Json.Serialization;

namespace Chrysalis.Tx.Models;

/// <summary>
/// Represents the protocol parameters response from the Blockfrost API.
/// </summary>
internal sealed class BlockfrostProtocolParametersResponse
{
    [JsonPropertyName("min_fee_a")]
    public ulong? MinFeeA { get; set; }

    [JsonPropertyName("min_fee_b")]
    public ulong? MinFeeB { get; set; }

    [JsonPropertyName("max_block_size")]
    public ulong? MaxBlockSize { get; set; }

    [JsonPropertyName("max_tx_size")]
    public ulong? MaxTxSize { get; set; }

    [JsonPropertyName("max_block_header_size")]
    public ulong? MaxBlockHeaderSize { get; set; }

    [JsonPropertyName("key_deposit")]
    public ulong? KeyDeposit { get; set; }

    [JsonPropertyName("pool_deposit")]
    public ulong? PoolDeposit { get; set; }

    [JsonPropertyName("e_max")]
    public ulong? EMax { get; set; }

    [JsonPropertyName("n_opt")]
    public ulong? NOpt { get; set; }

    [JsonPropertyName("a0")]
    public decimal? A0 { get; set; }

    [JsonPropertyName("rho")]
    public decimal? Rho { get; set; }

    [JsonPropertyName("tau")]
    public decimal? Tau { get; set; }

    [JsonPropertyName("protocol_major_ver")]
    public ulong? ProtocolMajorVer { get; set; }

    [JsonPropertyName("protocol_minor_ver")]
    public ulong? ProtocolMinorVer { get; set; }

    [JsonPropertyName("min_pool_cost")]
    public ulong? MinPoolCost { get; set; }

    [JsonPropertyName("cost_models_raw")]
    public Dictionary<string, long[]>? CostModelsRaw { get; init; }

    [JsonPropertyName("price_mem")]
    public decimal? PriceMem { get; set; }

    [JsonPropertyName("price_step")]
    public decimal? PriceStep { get; set; }

    [JsonPropertyName("max_tx_ex_mem")]
    public ulong? MaxTxExMem { get; set; }

    [JsonPropertyName("max_tx_ex_steps")]
    public ulong? MaxTxExSteps { get; set; }

    [JsonPropertyName("max_block_ex_mem")]
    public ulong? MaxBlockExMem { get; set; }

    [JsonPropertyName("max_block_ex_steps")]
    public ulong? MaxBlockExSteps { get; set; }

    [JsonPropertyName("max_val_size")]
    public ulong? MaxValSize { get; set; }

    [JsonPropertyName("collateral_percent")]
    public ulong? CollateralPercent { get; set; }

    [JsonPropertyName("max_collateral_inputs")]
    public ulong? MaxCollateralInputs { get; set; }

    [JsonPropertyName("coins_per_utxo_size")]
    public ulong? CoinsPerUtxoSize { get; set; }

    [JsonPropertyName("min_fee_ref_script_cost_per_byte")]
    public decimal? MinFeeRefScriptCostPerByte { get; set; }

    [JsonPropertyName("pvt_motion_no_confidence")]
    public decimal? PvtMotionNoConfidence { get; set; }

    [JsonPropertyName("pvt_committee_normal")]
    public decimal? PvtCommitteeNormal { get; set; }

    [JsonPropertyName("pvt_committee_no_confidence")]
    public decimal? PvtCommitteeNoConfidence { get; set; }

    [JsonPropertyName("pvt_hard_fork_initiation")]
    public decimal? PvtHardForkInitiation { get; set; }

    [JsonPropertyName("pvt_p_p_security_group")]
    public decimal? PvtPPSecurityGroup { get; set; }

    [JsonPropertyName("dvt_motion_no_confidence")]
    public decimal? DvtMotionNoConfidence { get; set; }

    [JsonPropertyName("dvt_committee_normal")]
    public decimal? DvtCommitteeNormal { get; set; }

    [JsonPropertyName("dvt_committee_no_confidence")]
    public decimal? DvtCommitteeNoConfidence { get; set; }

    [JsonPropertyName("dvt_update_to_constitution")]
    public decimal? DvtUpdateToConstitution { get; set; }

    [JsonPropertyName("dvt_hard_fork_initiation")]
    public decimal? DvtHardForkInitiation { get; set; }

    [JsonPropertyName("dvt_p_p_network_group")]
    public decimal? DvtPPNetworkGroup { get; set; }

    [JsonPropertyName("dvt_p_p_economic_group")]
    public decimal? DvtPPEconomicGroup { get; set; }

    [JsonPropertyName("dvt_p_p_technical_group")]
    public decimal? DvtPPTechnicalGroup { get; set; }

    [JsonPropertyName("dvt_p_p_gov_group")]
    public decimal? DvtPPGovGroup { get; set; }

    [JsonPropertyName("dvt_treasury_withdrawal")]
    public decimal? DvtTreasuryWithdrawal { get; set; }

    [JsonPropertyName("committee_min_size")]
    public ulong? CommitteeMinSize { get; set; }

    [JsonPropertyName("committee_max_term_length")]
    public ulong? CommitteeMaxTermLength { get; set; }

    [JsonPropertyName("gov_action_lifetime")]
    public ulong? GovActionLifetime { get; set; }

    [JsonPropertyName("gov_action_deposit")]
    public ulong? GovActionDeposit { get; set; }

    [JsonPropertyName("drep_deposit")]
    public ulong? DRepDeposit { get; set; }

    [JsonPropertyName("drep_activity")]
    public ulong? DRepActivity { get; set; }
}
