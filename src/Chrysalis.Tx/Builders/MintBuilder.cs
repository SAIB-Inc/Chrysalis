using Chrysalis.Codec.Serialization.Utils;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;

namespace Chrysalis.Tx.Builders;

/// <summary>
/// Fluent builder for constructing <see cref="MultiAssetMint"/> values.
/// Handles all nested dictionary and comparer ceremony internally.
/// </summary>
public class MintBuilder
{
    private readonly Dictionary<PolicyId, Dictionary<ReadOnlyMemory<byte>, long>> _byPolicy = [];

    private MintBuilder() { }

    /// <summary>
    /// Creates a new empty MintBuilder.
    /// </summary>
    public static MintBuilder Create() => new();

    /// <summary>
    /// Adds a token to mint or burn.
    /// </summary>
    /// <param name="policy">The policy ID.</param>
    /// <param name="assetNameHex">The hex-encoded asset name.</param>
    /// <param name="amount">The quantity to mint (positive) or burn (negative).</param>
    /// <returns>This builder for chaining.</returns>
    public MintBuilder AddToken(PolicyId policy, string assetNameHex, long amount) =>
        AddTyped(policy, Convert.FromHexString(assetNameHex), amount);

    /// <summary>
    /// Adds a token to mint or burn using the asset name bytes.
    /// </summary>
    /// <param name="policy">The policy ID.</param>
    /// <param name="assetName">The asset name bytes.</param>
    /// <param name="amount">The quantity to mint (positive) or burn (negative).</param>
    /// <returns>This builder for chaining.</returns>
    public MintBuilder AddToken(PolicyId policy, byte[] assetName, long amount) =>
        AddTyped(policy, assetName, amount);

    private MintBuilder AddTyped(PolicyId policyKey, ReadOnlyMemory<byte> assetName, long amount)
    {
        if (!_byPolicy.TryGetValue(policyKey, out Dictionary<ReadOnlyMemory<byte>, long>? bundle))
        {
            bundle = [with(ReadOnlyMemoryComparer.Instance)];
            _byPolicy[policyKey] = bundle;
        }

        bundle[assetName] = bundle.TryGetValue(assetName, out long existing)
            ? existing + amount
            : amount;

        return this;
    }

    internal MintBuilder AddMint(MultiAssetMint mint)
    {
        foreach (KeyValuePair<PolicyId, TokenBundleMint> policy in mint.Value)
        {
            foreach (KeyValuePair<ReadOnlyMemory<byte>, long> asset in policy.Value.Value)
            {
                _ = AddTyped(policy.Key, asset.Key, asset.Value);
            }
        }

        return this;
    }

    /// <summary>
    /// Builds the <see cref="MultiAssetMint"/> from the accumulated tokens.
    /// </summary>
    /// <returns>The constructed MultiAssetMint.</returns>
    public MultiAssetMint Build()
    {
        Dictionary<PolicyId, TokenBundleMint> multiAsset = [];
        foreach (KeyValuePair<PolicyId, Dictionary<ReadOnlyMemory<byte>, long>> entry in _byPolicy)
        {
            multiAsset[entry.Key] = TokenBundleMint.Create(CborMap<ReadOnlyMemory<byte>, long>.Create(entry.Value));
        }

        return MultiAssetMint.Create(CborMap<PolicyId, TokenBundleMint>.Create(multiAsset));
    }
}
