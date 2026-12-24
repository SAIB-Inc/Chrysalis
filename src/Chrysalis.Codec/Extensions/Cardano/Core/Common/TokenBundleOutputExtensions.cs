using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;

namespace Chrysalis.Codec;

/// <summary>
/// Extension methods for <see cref="TokenBundleOutput"/> to convert to a dictionary.
/// </summary>
public static class TokenBundleOutputExtensions
{
    /// <summary>
    /// Converts the token bundle output to a dictionary of upper-case hex asset name to quantity.
    /// </summary>
    /// <param name="self">The token bundle output instance.</param>
    /// <returns>The dictionary mapping upper-case hex asset names to quantities; a lookup ignores case.</returns>
    public static Dictionary<string, ulong> ToDictionary(this TokenBundleOutput self) => self.Value.ToHexKeyDictionary();
}
