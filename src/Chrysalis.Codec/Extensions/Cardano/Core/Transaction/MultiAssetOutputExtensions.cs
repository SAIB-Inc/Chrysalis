using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;

namespace Chrysalis.Codec;

/// <summary>
/// Extension methods for <see cref="MultiAssetOutput"/> to convert to a dictionary.
/// </summary>
public static class MultiAssetOutputExtensions
{
    /// <summary>
    /// Converts the multi-asset output to a dictionary of upper-case hex policy ID to token bundle.
    /// </summary>
    /// <param name="self">The multi-asset output instance.</param>
    /// <returns>The dictionary mapping upper-case hex policy IDs to token bundles; a lookup ignores case.</returns>
    public static Dictionary<string, TokenBundleOutput> ToDictionary(this MultiAssetOutput self) => self.Value.ToHexKeyDictionary();
}
