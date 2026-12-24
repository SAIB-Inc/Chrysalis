using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;

namespace Chrysalis.Tx.Extensions;

/// <summary>
/// Extension methods for working with Cardano multi-asset values.
/// </summary>
public static class MultiAssetExtensions
{
    /// <summary>
    /// Extracts the policy IDs from a multi-asset value as hex strings.
    /// </summary>
    /// <param name="self">The multi-asset value.</param>
    /// <returns>An enumerable of policy ID hex strings.</returns>
    public static IEnumerable<string> PolicyIds(this MultiAsset self) => self switch
    {
        MultiAssetOutput multiAssetOutput => multiAssetOutput.Value.Select(kv => Convert.ToHexString(kv.Key.AsSpan())),
        MultiAssetMint multiAssetMint => multiAssetMint.Value.Select(kv => Convert.ToHexString(kv.Key.AsSpan())),
        null => throw CborUnionWire.Uninitialized(nameof(MultiAsset))
    };

    /// <summary>
    /// Gets the token bundle for a specific policy ID as a dictionary of upper-case hex asset name to quantity; a lookup ignores case.
    /// </summary>
    /// <param name="self">The multi-asset value.</param>
    /// <param name="policyId">The policy ID hex string.</param>
    /// <returns>The token bundle dictionary, or null if not found.</returns>
    /// <exception cref="OverflowException">The selected mint bundle includes a negative quantity.</exception>
    public static Dictionary<string, ulong>? TokenBundleByPolicyId(this MultiAsset self, string policyId)
    {
        if (DecodePolicyId(policyId) is not { } policy) { return null; }
        return self switch
        {
            MultiAssetOutput output => FindTokenBundle(output.Value, policy, static bundle => bundle.ToDictionary()),
            MultiAssetMint mint => FindTokenBundle(mint.Value, policy, static bundle =>
            {
                CborMap<ReadOnlyMemory<byte>, long> entries = bundle.Value;
                Dictionary<string, ulong> result = [with(entries.Count, StringComparer.OrdinalIgnoreCase)];
                foreach ((ReadOnlyMemory<byte> asset, long qty) in entries) { result[Convert.ToHexString(asset.Span)] = checked((ulong)qty); }
                return result;
            }),
            null => throw CborUnionWire.Uninitialized(nameof(MultiAsset))
        };
    }

    /// <summary>Gets signed mint quantities (negative for burns) by upper-case hex asset name, in which a lookup ignores case, or null for an invalid or absent policy ID.</summary>
    public static Dictionary<string, long>? SignedTokenBundleByPolicyId(this MultiAssetMint self, string policyId) =>
        DecodePolicyId(policyId) is { } policy ? FindTokenBundle(self.Value, policy, TokenBundleMintExtensions.ToDictionary) : null;

    private static PolicyId? DecodePolicyId(string policyId)
    {
        ArgumentNullException.ThrowIfNull(policyId);
        return PolicyId.TryParse(policyId, out PolicyId policy) ? policy : null;
    }

    private static Dictionary<string, TQuantity>? FindTokenBundle<TBundle, TQuantity>(
        CborMap<PolicyId, TBundle> bundles,
        PolicyId policyId,
        Func<TBundle, Dictionary<string, TQuantity>> converter) =>
        bundles.TryGetValue(policyId, out TBundle? bundle) ? converter(bundle) : null;
}
