using System.Buffers;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Utils;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for <see cref="OutputValue"/> to access lovelace and multi-asset amounts.
/// </summary>
public static class ValueExtensions
{
    /// <summary>
    /// Value accessors across eras.
    /// </summary>
    /// <param name="self">The value instance.</param>
    extension(OutputValue self)
    {
        /// <summary>
        /// Gets the lovelace amount from the value.
        /// </summary>
        /// <value>The lovelace amount.</value>
        public ulong Lovelace => self switch
        {
            Lovelace lovelace => lovelace.Amount,
            LovelaceWithMultiAsset lovelaceWithMultiAsset => lovelaceWithMultiAsset.Amount,
            null => UnionRefusal.Default<ulong>(nameof(OutputValue))
        };
    }

    /// <summary>
    /// Gets the multi-asset dictionary from the value.
    /// </summary>
    /// <param name="self">The value instance.</param>
    /// <returns>The multi-asset dictionary mapping hex-encoded policy IDs to token bundles.</returns>
    public static Dictionary<string, TokenBundleOutput> ToDictionary(this OutputValue self) => self switch
    {
        LovelaceWithMultiAsset lovelaceWithMultiAsset => lovelaceWithMultiAsset.MultiAsset.ToDictionary(),
        _ => []
    };

    /// <summary>
    /// Gets the quantity of a specific asset identified by raw policy ID and asset name bytes.
    /// </summary>
    /// <param name="self">The value instance.</param>
    /// <param name="policyId">The policy ID bytes.</param>
    /// <param name="assetName">The asset name bytes.</param>
    /// <returns>The quantity, or null if the asset is not present.</returns>
    public static ulong? QuantityOf(this OutputValue self, PolicyId policyId, ReadOnlyMemory<byte> assetName) =>
        self is LovelaceWithMultiAsset multiAsset
            && multiAsset.MultiAsset.Value.TryGetValue(policyId, out TokenBundleOutput bundle)
            && bundle.Value.TryGetValue(assetName, out ulong quantity)
            ? quantity
            : null;

    /// <summary>
    /// Gets the quantity of a specific asset identified by its subject (policy ID + asset name).
    /// </summary>
    /// <param name="self">The value instance.</param>
    /// <param name="subject">The subject string (hex-encoded policy ID concatenated with hex-encoded asset name).</param>
    /// <returns>The quantity, or null if the asset is not present or the value has no multi-assets.</returns>
    public static ulong? QuantityOf(this OutputValue self, string subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        if (self is not LovelaceWithMultiAsset || subject.Length is < 56 or > 120 || (subject.Length & 1) != 0)
        {
            return null;
        }

        byte[] id = new byte[subject.Length / 2];
        return Convert.FromHexString(subject, id, out _, out _) == OperationStatus.Done
            ? self.QuantityOf(new PolicyId(id.AsSpan(0, 28)), id.AsMemory(28))
            : null;
    }

    /// <summary>
    /// Gets the quantity of a specific asset identified by hex-encoded policy ID and asset name.
    /// </summary>
    /// <param name="self">The value instance.</param>
    /// <param name="policyIdHex">The hex-encoded policy ID (56 characters).</param>
    /// <param name="assetNameHex">The hex-encoded asset name.</param>
    /// <returns>The quantity, or null if the asset is not present or a hex string is not valid.</returns>
    public static ulong? QuantityOf(this OutputValue self, string policyIdHex, string assetNameHex)
    {
        ArgumentNullException.ThrowIfNull(policyIdHex);
        ArgumentNullException.ThrowIfNull(assetNameHex);
        byte[] policy = new byte[PolicyId.Size];
        byte[] name = new byte[assetNameHex.Length / 2];
        return policyIdHex.Length == PolicyId.Size * 2
            && Convert.FromHexString(policyIdHex, policy, out _, out _) == OperationStatus.Done
            && Convert.FromHexString(assetNameHex, name, out _, out _) == OperationStatus.Done
            ? self.QuantityOf(new PolicyId(policy), name)
            : null;
    }

    /// <summary>
    /// Adds a token to the value, returning a new <see cref="LovelaceWithMultiAsset"/>.
    /// If the value is <see cref="Lovelace"/>, promotes it automatically.
    /// If a token with the same policy and name already exists, the quantities are added. A zero amount returns the value unchanged.
    /// </summary>
    /// <param name="self">The value to extend.</param>
    /// <param name="policyIdHex">The hex-encoded policy ID (56 characters).</param>
    /// <param name="assetNameHex">The hex-encoded asset name.</param>
    /// <param name="amount">The token quantity.</param>
    /// <returns>A new value containing the original lovelace plus all tokens.</returns>
    /// <exception cref="OverflowException">A token sum exceeds ulong.MaxValue.</exception>
    public static OutputValue WithToken(this OutputValue self, string policyIdHex, string assetNameHex, ulong amount)
    {
        ArgumentNullException.ThrowIfNull(policyIdHex);
        ArgumentNullException.ThrowIfNull(assetNameHex);
        return self.WithToken(Convert.FromHexString(policyIdHex), Convert.FromHexString(assetNameHex), amount);
    }

    /// <summary>
    /// Adds a token to the value using raw byte arrays for policy ID and asset name. A zero amount returns the value unchanged.
    /// </summary>
    /// <exception cref="OverflowException">A token sum exceeds ulong.MaxValue.</exception>
    public static OutputValue WithToken(this OutputValue self, byte[] policyId, byte[] assetName, ulong amount)
    {
        ArgumentNullException.ThrowIfNull(policyId);
        ArgumentNullException.ThrowIfNull(assetName);

        if (amount == 0)
        {
            return self;
        }

        ulong lovelace = self.Lovelace;
        Dictionary<PolicyId, Dictionary<ReadOnlyMemory<byte>, ulong>> byPolicy = [];
        CollectTokens(self, byPolicy);

        PolicyId policyKey = new(policyId);
        ReadOnlyMemory<byte> nameKey = assetName;

        if (!byPolicy.TryGetValue(policyKey, out Dictionary<ReadOnlyMemory<byte>, ulong>? bundle))
        {
            bundle = [with(ReadOnlyMemoryComparer.Instance)];
            byPolicy[policyKey] = bundle;
        }

        bundle[nameKey] = bundle.TryGetValue(nameKey, out ulong existingAmount)
            ? checked(existingAmount + amount)
            : amount;

        return LovelaceWithMultiAsset.Create(lovelace, BuildMultiAsset(byPolicy));
    }

    /// <summary>
    /// Flattens the value into a dictionary of asset quantities.
    /// Keys: "lovelace" for ADA, hex-encoded "policyId + assetName" for tokens.
    /// </summary>
    public static Dictionary<string, ulong> ToAssetDictionary(this OutputValue self)
    {
        Dictionary<string, ulong> result = new(StringComparer.OrdinalIgnoreCase)
        {
            ["lovelace"] = self.Lovelace
        };

        if (self is LovelaceWithMultiAsset multiAsset)
        {
            foreach (KeyValuePair<PolicyId, TokenBundleOutput> policyEntry in multiAsset.MultiAsset.Value)
            {
                string policyHex = policyEntry.Key.ToString();
                foreach (KeyValuePair<ReadOnlyMemory<byte>, ulong> token in policyEntry.Value.Value)
                {
                    string key = string.Concat(policyHex, Convert.ToHexStringLower(token.Key.Span));
                    result[key] = token.Value;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Enumerates all tokens in the value as (PolicyId, AssetName, Quantity) tuples.
    /// Does not include the lovelace amount.
    /// </summary>
    public static IEnumerable<(string PolicyId, string AssetName, ulong Quantity)> ToAssetList(this OutputValue self)
    {
        if (self is not LovelaceWithMultiAsset multiAsset)
        {
            yield break;
        }

        foreach (KeyValuePair<PolicyId, TokenBundleOutput> policyEntry in
            (IEnumerable<KeyValuePair<PolicyId, TokenBundleOutput>>)multiAsset.MultiAsset.Value)
        {
            string policyHex = policyEntry.Key.ToString();
            foreach (KeyValuePair<ReadOnlyMemory<byte>, ulong> token in
                (IEnumerable<KeyValuePair<ReadOnlyMemory<byte>, ulong>>)policyEntry.Value.Value)
            {
                yield return (policyHex, Convert.ToHexStringLower(token.Key.Span), token.Value);
            }
        }
    }

    /// <summary>
    /// Returns a new value with the lovelace amount changed, preserving any multi-assets.
    /// </summary>
    /// <param name="self">The value instance.</param>
    /// <param name="lovelace">The new lovelace amount.</param>
    /// <returns>A new value with the adjusted lovelace.</returns>
    public static OutputValue WithLovelace(this OutputValue self, ulong lovelace) => self switch
    {
        LovelaceWithMultiAsset multiAsset => LovelaceWithMultiAsset.Create(lovelace, multiAsset.MultiAsset),
        Lovelace => Lovelace.Create(lovelace),
        null => throw CborUnionWire.Uninitialized(nameof(OutputValue))
    };

    /// <summary>
    /// Merges two values by adding lovelace and combining all tokens.
    /// If both values contain the same token, quantities are summed.
    /// </summary>
    /// <param name="self">The first value.</param>
    /// <param name="other">The value to merge in.</param>
    /// <returns>A new value containing the combined lovelace and all tokens from both values.</returns>
    /// <exception cref="OverflowException">A lovelace or token sum exceeds ulong.MaxValue.</exception>
    public static OutputValue Merge(this OutputValue self, OutputValue other)
    {
        ulong lovelace = checked(self.Lovelace + other.Lovelace);
        Dictionary<PolicyId, Dictionary<ReadOnlyMemory<byte>, ulong>> byPolicy = [];

        CollectTokens(self, byPolicy);
        MergeTokens(other, byPolicy);

        return OutputValue.FromPolicyMap(lovelace, byPolicy);
    }

    /// <summary>
    /// Subtracts another value's lovelace and tokens from this value, each clamped at zero; a token this value does not hold is ignored.
    /// Tokens that reach zero are removed; lovelace alone is returned if no tokens remain.
    /// </summary>
    /// <param name="self">The value to subtract from.</param>
    /// <param name="other">The value to subtract.</param>
    /// <returns>A new value with the remaining lovelace and tokens.</returns>
    public static OutputValue Subtract(this OutputValue self, OutputValue other)
    {
        ulong selfLovelace = self.Lovelace;
        ulong otherLovelace = other.Lovelace;
        ulong lovelace = selfLovelace > otherLovelace ? selfLovelace - otherLovelace : 0;

        Dictionary<PolicyId, Dictionary<ReadOnlyMemory<byte>, ulong>> byPolicy = [];
        CollectTokens(self, byPolicy);

        if (other is LovelaceWithMultiAsset otherMulti)
        {
            foreach (KeyValuePair<PolicyId, TokenBundleOutput> policyEntry in otherMulti.MultiAsset.Value)
            {
                if (byPolicy.TryGetValue(policyEntry.Key, out Dictionary<ReadOnlyMemory<byte>, ulong>? bundle))
                {
                    foreach (KeyValuePair<ReadOnlyMemory<byte>, ulong> token in policyEntry.Value.Value)
                    {
                        if (bundle.TryGetValue(token.Key, out ulong existing))
                        {
                            ulong remaining = existing > token.Value ? existing - token.Value : 0;
                            if (remaining > 0)
                            {
                                bundle[token.Key] = remaining;
                            }
                            else
                            {
                                _ = bundle.Remove(token.Key);
                            }
                        }
                    }

                    if (bundle.Count == 0)
                    {
                        _ = byPolicy.Remove(policyEntry.Key);
                    }
                }
            }
        }

        return OutputValue.FromPolicyMap(lovelace, byPolicy);
    }

    /// <summary>Output value factories.</summary>
    extension(OutputValue)
    {
        /// <summary>
        /// Creates a value from a lovelace amount and quantities grouped by policy ID and asset name.
        /// Returns lovelace alone if the policy map is empty.
        /// </summary>
        /// <exception cref="ArgumentException">A policy ID or asset name appears twice by byte content.</exception>
        public static OutputValue FromPolicyMap(ulong lovelace, Dictionary<PolicyId, Dictionary<ReadOnlyMemory<byte>, ulong>> byPolicy)
        {
            ArgumentNullException.ThrowIfNull(byPolicy);
            return byPolicy.Count == 0
                ? Types.Cardano.Core.Common.Lovelace.Create(lovelace)
                : LovelaceWithMultiAsset.Create(lovelace, BuildMultiAsset(byPolicy));
        }
    }

    private static void CollectTokens(OutputValue value, Dictionary<PolicyId, Dictionary<ReadOnlyMemory<byte>, ulong>> byPolicy)
    {
        if (value is LovelaceWithMultiAsset existing)
        {
            foreach (KeyValuePair<PolicyId, TokenBundleOutput> policyEntry in existing.MultiAsset.Value)
            {
                Dictionary<ReadOnlyMemory<byte>, ulong> tokens = [with(ReadOnlyMemoryComparer.Instance)];
                foreach (KeyValuePair<ReadOnlyMemory<byte>, ulong> token in policyEntry.Value.Value)
                {
                    tokens[token.Key] = token.Value;
                }
                byPolicy[policyEntry.Key] = tokens;
            }
        }
    }

    private static void MergeTokens(OutputValue value, Dictionary<PolicyId, Dictionary<ReadOnlyMemory<byte>, ulong>> byPolicy)
    {
        if (value is LovelaceWithMultiAsset other)
        {
            foreach (KeyValuePair<PolicyId, TokenBundleOutput> policyEntry in other.MultiAsset.Value)
            {
                if (!byPolicy.TryGetValue(policyEntry.Key, out Dictionary<ReadOnlyMemory<byte>, ulong>? bundle))
                {
                    bundle = [with(ReadOnlyMemoryComparer.Instance)];
                    byPolicy[policyEntry.Key] = bundle;
                }

                foreach (KeyValuePair<ReadOnlyMemory<byte>, ulong> token in policyEntry.Value.Value)
                {
                    bundle[token.Key] = bundle.TryGetValue(token.Key, out ulong existing)
                        ? checked(existing + token.Value)
                        : token.Value;
                }
            }
        }
    }

    private static MultiAssetOutput BuildMultiAsset(Dictionary<PolicyId, Dictionary<ReadOnlyMemory<byte>, ulong>> byPolicy)
    {
        Dictionary<PolicyId, TokenBundleOutput> multiAsset = [];
        foreach (KeyValuePair<PolicyId, Dictionary<ReadOnlyMemory<byte>, ulong>> entry in byPolicy)
        {
            CborMap<ReadOnlyMemory<byte>, ulong> bundle = CborMap<ReadOnlyMemory<byte>, ulong>.Create(entry.Value);
            if (bundle.Count != entry.Value.Count || !multiAsset.TryAdd(entry.Key, TokenBundleOutput.Create(bundle)))
            {
                throw new ArgumentException("A policy ID or asset name appears twice.", nameof(byPolicy));
            }
        }
        return MultiAssetOutput.Create(CborMap<PolicyId, TokenBundleOutput>.Create(multiAsset));
    }
}
