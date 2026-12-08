using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Codec;

/// <summary>
/// Extension methods for <see cref="Anchor"/> to access the URL.
/// </summary>
public static class AnchorExtensions
{
    /// <summary>
    /// Gets the anchor URL as a <see cref="Uri"/>.
    /// </summary>
    /// <param name="self">The anchor instance.</param>
    /// <returns>The anchor URL.</returns>
    public static Uri Url(this Anchor self) => new(self.Url);
}
