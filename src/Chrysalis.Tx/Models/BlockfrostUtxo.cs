using System.Text.Json.Serialization;

namespace Chrysalis.Tx.Models;

/// <summary>
/// Represents a UTxO response from the Blockfrost API.
/// </summary>
internal sealed class BlockfrostUtxo
{
    [JsonPropertyName("address")]
    public string? Address { get; set; }

    [JsonPropertyName("tx_hash")]
    public string? TxHash { get; set; }

    [JsonPropertyName("output_index")]
    public ulong? OutputIndex { get; set; }

    [JsonPropertyName("amount")]
    public List<Amount>? Amount { get; init; }

    [JsonPropertyName("data_hash")]
    public string? DataHash { get; set; }

    [JsonPropertyName("inline_datum")]
    public string? InlineDatum { get; set; }

    [JsonPropertyName("reference_script_hash")]
    public string? ReferenceScriptHash { get; set; }

    [JsonPropertyName("consumed_by_tx")]
    public string? ConsumedByTx { get; set; }
}

/// <summary>
/// Represents an amount entry in a Blockfrost UTxO response.
/// </summary>
internal sealed class Amount
{
    [JsonPropertyName("unit")]
    public string? Unit { get; set; }

    [JsonPropertyName("quantity")]
    public ulong? Quantity { get; set; }
}

/// <summary>
/// Represents a metadata response item from the Blockfrost API.
/// </summary>
/// <param name="Label">The metadata label.</param>
/// <param name="Metadata">The hexadecimal CBOR of the single-label map.</param>
internal sealed record BlockfrostMetadataResponse(
    [property: JsonPropertyName("label")] ulong? Label,
    [property: JsonPropertyName("metadata")] string? Metadata);
