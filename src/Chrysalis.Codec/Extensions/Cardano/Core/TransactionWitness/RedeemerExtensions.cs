using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec;

/// <summary>
/// Extension methods for <see cref="Redeemers"/> to read the redeemer entries.
/// </summary>
public static class RedeemerExtensions
{
    /// <summary>
    /// Reads the redeemers of either form as a list of redeemer entries.
    /// </summary>
    /// <param name="self">The redeemers instance.</param>
    /// <returns>The read-only list of redeemer entries; the map form joins each key and value into one entry. Empty if the redeemers are unset.</returns>
    public static IReadOnlyList<RedeemerEntry> Entries(this Redeemers self) => self switch
    {
        RedeemerList list => list.Value,
        RedeemerMap map => [.. map.Value.Select(pair => InputExtensions.CombineRedeemerEntry(pair.Key, pair.Value))],
        _ => []
    };
}
