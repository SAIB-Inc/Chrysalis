using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;

namespace Chrysalis.Codec;

/// <summary>
/// Extension methods for <see cref="TokenBundleMint"/> to access the mint values.
/// </summary>
public static class TokenBundleMintExtensions
{
    /// <summary>
    /// Gets the mint dictionary mapping upper-case hex asset names to signed quantities; a lookup ignores case.
    /// </summary>
    /// <param name="self">The token bundle mint instance.</param>
    /// <returns>The mint dictionary.</returns>
    public static Dictionary<string, long> ToDictionary(this TokenBundleMint self) => self.Value.ToHexKeyDictionary();
}
