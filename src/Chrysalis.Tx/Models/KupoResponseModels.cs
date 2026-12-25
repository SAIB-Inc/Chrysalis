using System.Text.Json.Serialization;

namespace Chrysalis.Tx.Models;

/// <summary>
/// Represents the value portion of a Kupo UTxO match response.
/// </summary>
/// <param name="Coins">The lovelace amount.</param>
/// <param name="Assets">Optional dictionary of asset identifiers to quantities.</param>
internal sealed record KupoValue(
    [property: JsonPropertyName("coins"), JsonRequired] ulong Coins,
    [property: JsonPropertyName("assets")] Dictionary<string, ulong>? Assets);

/// <summary>
/// Represents a script attached to a Kupo UTxO match.
/// </summary>
/// <param name="Language">The script language (native, plutus:v1, plutus:v2, plutus:v3, plutus:v4).</param>
/// <param name="Script">The hex-encoded script bytes.</param>
internal sealed record KupoScript(
    [property: JsonPropertyName("language"), JsonRequired] string Language,
    [property: JsonPropertyName("script"), JsonRequired] string Script);

/// <summary>
/// Represents a complete Kupo UTxO match response.
/// </summary>
/// <param name="TransactionId">The transaction ID that created this UTxO.</param>
/// <param name="OutputIndex">The output index within the transaction.</param>
/// <param name="Address">The Bech32 address of the UTxO.</param>
/// <param name="Value">The value held by the UTxO.</param>
/// <param name="DatumHash">Optional datum hash.</param>
/// <param name="Datum">Optional inline datum hex.</param>
/// <param name="DatumType">The datum type (inline or hash).</param>
/// <param name="ScriptHash">Optional script hash.</param>
/// <param name="Script">Optional attached script.</param>
internal sealed record KupoMatch(
    [property: JsonPropertyName("transaction_id"), JsonRequired] string TransactionId,
    [property: JsonPropertyName("output_index"), JsonRequired] int OutputIndex,
    [property: JsonPropertyName("address"), JsonRequired] string Address,
    [property: JsonPropertyName("value"), JsonRequired] KupoValue Value,
    [property: JsonPropertyName("datum_hash")] string? DatumHash,
    [property: JsonPropertyName("datum")] string? Datum,
    [property: JsonPropertyName("datum_type")] string? DatumType,
    [property: JsonPropertyName("script_hash")] string? ScriptHash,
    [property: JsonPropertyName("script")] KupoScript? Script);
