using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;

namespace Chrysalis.Tx.Utils;

/// <summary>
/// Available coin selection strategies.
/// </summary>
public enum CoinSelectionStrategy
{
    /// <summary>Greedy largest-first selection. Simple, deterministic.</summary>
    LargestFirst,

    /// <summary>CIP-2 random-improve with multi-asset support. Minimizes change fragmentation.</summary>
    RandomImprove,
}

/// <summary>
/// Implements coin selection algorithms for Cardano transaction building.
/// </summary>
public static class CoinSelectionUtil
{
    /// <summary>
    /// Selects UTxOs using the specified strategy to satisfy the requested amounts.
    /// When <paramref name="maxInputs"/> UTxOs are selected and the need is still not covered, the selection is made again, largest first by the asset still short.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="strategy"/> is not a defined strategy.</exception>
    public static CoinSelectionResult Select(
        List<ResolvedInput> availableUtxos,
        List<OutputValue> requestedAmount,
        CoinSelectionStrategy strategy = CoinSelectionStrategy.LargestFirst,
        int maxInputs = int.MaxValue) => strategy switch
        {
            CoinSelectionStrategy.LargestFirst => LargestFirstAlgorithm(availableUtxos, requestedAmount, maxInputs),
            CoinSelectionStrategy.RandomImprove => RandomImproveAlgorithm(availableUtxos, requestedAmount, maxInputs),
            _ => throw new ArgumentOutOfRangeException(nameof(strategy), strategy, "Undefined coin selection strategy."),
        };

    /// <summary>
    /// Selects UTxOs using the largest-first algorithm to satisfy the requested amounts.
    /// </summary>
    /// <param name="availableUtxos">The available UTxOs to select from.</param>
    /// <param name="requestedAmount">The required output values.</param>
    /// <param name="maxInputs">Maximum number of inputs to select.</param>
    /// <returns>A coin selection result with selected inputs and change.</returns>
    private static CoinSelectionResult LargestFirstAlgorithm(
    List<ResolvedInput> availableUtxos,
    List<OutputValue> requestedAmount,
    int maxInputs = int.MaxValue
    )
    {
        if (availableUtxos == null || availableUtxos.Count == 0)
        {
            throw new InvalidOperationException("UTxO Balance Insufficient");
        }

        if (requestedAmount == null || requestedAmount.Count <= 0)
        {
            throw new ArgumentException("Requested amount must be greater than zero", nameof(requestedAmount));
        }

        ulong requestedLovelace = 0;
        Dictionary<string, ulong> requiredAssets = [];
        bool isLovelaceOnlyRequest = true;

        foreach (OutputValue value in requestedAmount)
        {
            requestedLovelace += value.Lovelace;

            if (value is LovelaceWithMultiAsset lovelaceWithMultiAsset)
            {
                ExtractAssets(lovelaceWithMultiAsset.MultiAsset, requiredAssets);

                if (requiredAssets.Count > 0)
                {
                    isLovelaceOnlyRequest = false;
                }
            }
        }

        List<ResolvedInput> selectedUtxos = [];

        List<UtxoInfo> utxoInfo = [.. availableUtxos.Select(utxo =>
        {
            OutputValue amount = utxo.Output.Amount;
            bool isLovelaceOnly = amount is not LovelaceWithMultiAsset;

            int assetsCovered = 0;
            Dictionary<string, ulong> utxoAssets = [];

            if (amount is LovelaceWithMultiAsset lovelaceWithMultiAsset)
            {
                ExtractAssets(lovelaceWithMultiAsset.MultiAsset, utxoAssets);

                foreach (KeyValuePair<string, ulong> requiredAsset in requiredAssets)
                {
                    if (utxoAssets.TryGetValue(requiredAsset.Key, out ulong assetAmount) &&
                        assetAmount > 0)
                    {
                        assetsCovered++;
                    }
                }
            }

            return new UtxoInfo(utxo, amount.Lovelace, isLovelaceOnly, assetsCovered, utxoAssets);
        })];

        if (isLovelaceOnlyRequest)
        {
            utxoInfo.Sort((a, b) =>
            {
                return a.IsLovelaceOnly != b.IsLovelaceOnly ? (a.IsLovelaceOnly ? -1 : 1) : b.Lovelace.CompareTo(a.Lovelace);
            });
        }
        else
        {
            utxoInfo.Sort((a, b) =>
            {
                int assetCompare = b.AssetsCovered.CompareTo(a.AssetsCovered);
                return assetCompare != 0 ? assetCompare : b.Lovelace.CompareTo(a.Lovelace);
            });
        }

        Dictionary<string, ulong> requestedAssets = [with(requiredAssets)];
        ulong selectedLovelace = 0;
        int selectedCount = 0;
        foreach (UtxoInfo info in utxoInfo)
        {
            if (selectedCount >= maxInputs)
            {
                break;
            }

            if (selectedLovelace >= requestedLovelace && requiredAssets.Count == 0)
            {
                break;
            }

            if (info.AssetsCovered == 0 && selectedLovelace >= requestedLovelace)
            {
                continue;
            }

            selectedUtxos.Add(info.Utxo);
            selectedLovelace += info.Lovelace;

            if (info.AssetsCovered > 0)
            {
                foreach (KeyValuePair<string, ulong> asset in info.Assets)
                {
                    if (requiredAssets.TryGetValue(asset.Key, out ulong requiredAmount2))
                    {
                        requiredAssets[asset.Key] = requiredAmount2 >= asset.Value ? requiredAmount2 - asset.Value : 0;
                        if (requiredAssets[asset.Key] == 0)
                        {
                            _ = requiredAssets.Remove(asset.Key);
                        }
                    }
                }
            }
            selectedCount++;
        }

        // The order that suits the request can fill the limit with inputs that do not cover it, as plain UTxOs sorted first do for a large one.
        // Select again, largest first by the asset still short.
        bool limited = (selectedLovelace < requestedLovelace || requiredAssets.Count > 0) && selectedCount >= maxInputs && selectedCount < utxoInfo.Count;
        if (limited)
        {
            (selectedUtxos, selectedLovelace, requiredAssets) = LargestByShortage(availableUtxos, requestedLovelace, requestedAssets, maxInputs);
        }

        if (selectedLovelace < requestedLovelace)
        {
            throw new InvalidOperationException(limited
                ? $"UTxO Balance Insufficient - need {requestedLovelace} lovelace but a selection within the input limit of {maxInputs} reaches only {selectedLovelace}"
                : $"UTxO Balance Insufficient - need {requestedLovelace} lovelace but only found {selectedLovelace}");
        }

        if (requiredAssets.Count > 0)
        {
            throw new InvalidOperationException(limited
                ? $"UTxO Balance Insufficient - missing assets: {string.Join(", ", requiredAssets.Keys)} within the input limit of {maxInputs}"
                : $"UTxO Balance Insufficient - missing assets: {string.Join(", ", requiredAssets.Keys)}");
        }

        ulong lovelaceChange = selectedLovelace - requestedLovelace;
        Dictionary<PolicyId, TokenBundleOutput> assetsChange = CalculateAssetsChange(selectedUtxos, requestedAmount);

        return new CoinSelectionResult
        {
            Inputs = selectedUtxos,
            LovelaceChange = lovelaceChange,
            AssetsChange = assetsChange
        };
    }

    /// <summary>
    /// Selects the UTxO that holds the most of the asset still short, or of lovelace once every asset is covered, and again,
    /// until the need is covered, no UTxO holds what is short, or <paramref name="maxInputs"/> UTxOs are selected.
    /// </summary>
    /// <returns>The selected UTxOs, their lovelace and the assets still short.</returns>
    private static (List<ResolvedInput> Inputs, ulong Lovelace, Dictionary<string, ulong> Missing) LargestByShortage(
        List<ResolvedInput> availableUtxos,
        ulong requestedLovelace,
        Dictionary<string, ulong> requestedAssets,
        int maxInputs)
    {
        List<ResolvedInput> selected = [];
        List<int> left = [.. Enumerable.Range(0, availableUtxos.Count)];
        Dictionary<string, ulong> missing = [with(requestedAssets)];
        ulong lovelace = 0;

        while (selected.Count < maxInputs && left.Count > 0 && (lovelace < requestedLovelace || missing.Count > 0))
        {
            string? shortAsset = missing.Keys.FirstOrDefault();
            int next = left.MaxBy(i => HeldOf(availableUtxos[i], shortAsset));
            if (HeldOf(availableUtxos[next], shortAsset) == 0)
            {
                break;
            }

            _ = left.Remove(next);
            ResolvedInput utxo = availableUtxos[next];
            selected.Add(utxo);
            lovelace += utxo.Output.Amount.Lovelace;

            foreach (string asset in requestedAssets.Keys)
            {
                if (missing.TryGetValue(asset, out ulong needed) && utxo.Output.Amount.QuantityOf(asset) is { } held)
                {
                    if (held >= needed)
                    {
                        _ = missing.Remove(asset);
                    }
                    else
                    {
                        missing[asset] = needed - held;
                    }
                }
            }
        }

        return (selected, lovelace, missing);
    }

    // What the UTxO holds of the asset, or of lovelace when no asset is named.
    private static ulong HeldOf(ResolvedInput utxo, string? asset) =>
        asset is null ? utxo.Output.Amount.Lovelace : utxo.Output.Amount.QuantityOf(asset) ?? 0;

    /// <summary>
    /// CIP-2 random-improve coin selection with multi-asset support.
    /// Three phases: random selection per asset, improvement swaps, ADA coverage.
    /// </summary>
    private static CoinSelectionResult RandomImproveAlgorithm(
        List<ResolvedInput> availableUtxos,
        List<OutputValue> requestedAmount,
        int maxInputs = int.MaxValue)
    {
        if (availableUtxos == null || availableUtxos.Count == 0)
        {
            throw new InvalidOperationException("UTxO Balance Insufficient");
        }

        ArgumentNullException.ThrowIfNull(requestedAmount);

        ulong requestedLovelace = 0;
        Dictionary<string, ulong> requiredAssets = [];

        foreach (OutputValue value in requestedAmount)
        {
            requestedLovelace += value.Lovelace;
            if (value is LovelaceWithMultiAsset lma)
            {
                ExtractAssets(lma.MultiAsset, requiredAssets);
            }
        }

        List<int> availableIndices = [.. Enumerable.Range(0, availableUtxos.Count)];
        HashSet<int> selectedIndices = [];

        // Phase 1: Random selection — for each asset, randomly pick UTxOs until covered
        // First cover multi-asset requirements
        foreach (KeyValuePair<string, ulong> required in requiredAssets)
        {
            ulong remaining = required.Value;
            // Inputs taken for an earlier asset count toward this one.
            foreach (int taken in selectedIndices)
            {
                ulong held = availableUtxos[taken].Output.Amount.QuantityOf(required.Key) ?? 0;
                remaining = remaining > held ? remaining - held : 0;
            }
            List<int> candidates = [.. availableIndices
                .Where(i => !selectedIndices.Contains(i) && availableUtxos[i].Output.Amount.QuantityOf(required.Key) is not null)];

            Shuffle(candidates);

            foreach (int idx in candidates)
            {
                if (remaining == 0 || selectedIndices.Count >= maxInputs)
                {
                    break;
                }

                _ = selectedIndices.Add(idx);
                ulong amount = availableUtxos[idx].Output.Amount.QuantityOf(required.Key) ?? 0;
                remaining = remaining > amount ? remaining - amount : 0;
            }

            // Random picks that filled the limit do not show that the pool cannot cover the asset: fall back to largest first, as CIP-2 does.
            if (remaining > 0 && selectedIndices.Count >= maxInputs)
            {
                return LargestFirstAlgorithm(availableUtxos, requestedAmount, maxInputs);
            }

            if (remaining > 0)
            {
                throw new InvalidOperationException($"UTxO Balance Insufficient - missing asset: {required.Key}");
            }
        }

        // Cover lovelace
        ulong selectedLovelace = 0;
        foreach (int i in selectedIndices)
        {
            selectedLovelace += availableUtxos[i].Output.Amount.Lovelace;
        }
        if (selectedLovelace < requestedLovelace)
        {
            List<int> lovelaceCandidates = [.. availableIndices
                .Where(i => !selectedIndices.Contains(i))];

            Shuffle(lovelaceCandidates);

            foreach (int idx in lovelaceCandidates)
            {
                if (selectedLovelace >= requestedLovelace || selectedIndices.Count >= maxInputs)
                {
                    break;
                }

                _ = selectedIndices.Add(idx);
                selectedLovelace += availableUtxos[idx].Output.Amount.Lovelace;
            }
        }

        if (selectedLovelace < requestedLovelace && selectedIndices.Count >= maxInputs)
        {
            return LargestFirstAlgorithm(availableUtxos, requestedAmount, maxInputs);
        }

        if (selectedLovelace < requestedLovelace)
        {
            throw new InvalidOperationException($"UTxO Balance Insufficient - need {requestedLovelace} lovelace but only found {selectedLovelace}");
        }

        // Phase 2: Improvement — try swapping selected inputs with remaining ones
        // to get closer to ideal target (2x requested, capped at 3x)
        ulong idealLovelace = requestedLovelace * 2;
        ulong maxLovelace = requestedLovelace * 3;

        List<int> remaining2 = [.. availableIndices.Where(i => !selectedIndices.Contains(i))];
        Shuffle(remaining2);

        foreach (int candidateIdx in remaining2)
        {
            if (selectedIndices.Count >= maxInputs)
            {
                break;
            }

            ulong candidateLovelace = availableUtxos[candidateIdx].Output.Amount.Lovelace;
            ulong newTotal = selectedLovelace + candidateLovelace;

            // Only add if it improves (gets closer to ideal without exceeding max)
            if (newTotal <= maxLovelace &&
                Math.Abs((long)newTotal - (long)idealLovelace) < Math.Abs((long)selectedLovelace - (long)idealLovelace))
            {
                _ = selectedIndices.Add(candidateIdx);
                selectedLovelace = newTotal;
            }
        }

        // Phase 3: Build result
        List<ResolvedInput> selectedUtxos = [.. selectedIndices.Select(i => availableUtxos[i])];
        ulong lovelaceChange = selectedLovelace - requestedLovelace;
        Dictionary<PolicyId, TokenBundleOutput> assetsChange = CalculateAssetsChange(selectedUtxos, requestedAmount);

        return new CoinSelectionResult
        {
            Inputs = selectedUtxos,
            LovelaceChange = lovelaceChange,
            AssetsChange = assetsChange
        };
    }

    private static void Shuffle(List<int> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = System.Security.Cryptography.RandomNumberGenerator.GetInt32(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    private static void ExtractAssets(
        MultiAssetOutput multiAsset,
        Dictionary<string, ulong> assetDict)
    {
        if (multiAsset.Value.IsEmpty)
        {
            return;
        }

        List<string> policies = MultiAssetExtensions.PolicyIds(multiAsset)?.ToList() ?? [];

        foreach (string policy in policies)
        {
            Dictionary<string, ulong> tokenBundle = MultiAssetExtensions.TokenBundleByPolicyId(multiAsset, policy) ?? [];

            foreach (KeyValuePair<string, ulong> token in tokenBundle)
            {
                string assetKey = (policy + token.Key).ToUpperInvariant();

                assetDict[assetKey] = !assetDict.TryGetValue(assetKey, out ulong existingAmount)
                    ? token.Value
                    : existingAmount + token.Value;
            }
        }
    }

    private static Dictionary<PolicyId, TokenBundleOutput> CalculateAssetsChange(
    List<ResolvedInput> selectedUtxos,
    List<OutputValue> requestedAmounts)
    {
        TransactionBuilderExtensions.NetValue net = new();
        foreach (ResolvedInput utxo in selectedUtxos)
        {
            net.Add(utxo.Output.Amount, 1);
        }
        foreach (OutputValue value in requestedAmounts)
        {
            net.Add(value, -1);
        }

        Dictionary<PolicyId, TokenBundleOutput> assetsChange = [];
        foreach ((PolicyId policyId, Dictionary<ReadOnlyMemory<byte>, ulong> tokens) in net.Tokens(1))
        {
            assetsChange[policyId] = TokenBundleOutput.Create(CborMap<ReadOnlyMemory<byte>, ulong>.Create(tokens));
        }

        return assetsChange;
    }

    private sealed record UtxoInfo(ResolvedInput Utxo, ulong Lovelace, bool IsLovelaceOnly, int AssetsCovered, Dictionary<string, ulong> Assets);
}

/// <summary>
/// Represents the result of a coin selection algorithm.
/// </summary>
public record CoinSelectionResult
{
    /// <summary>
    /// Gets or sets the selected input UTxOs.
    /// </summary>
    public List<ResolvedInput> Inputs { get; init; } = [];

    /// <summary>
    /// Gets or sets the lovelace change amount.
    /// </summary>
    public ulong LovelaceChange { get; set; }

    /// <summary>
    /// Gets or sets the multi-asset change amounts.
    /// </summary>
    public Dictionary<PolicyId, TokenBundleOutput> AssetsChange { get; init; } = [];
}
