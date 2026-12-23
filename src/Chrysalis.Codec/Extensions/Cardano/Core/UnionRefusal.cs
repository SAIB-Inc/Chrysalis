using Chrysalis.Codec.Serialization;

namespace Chrysalis.Codec;

/// <summary>
/// The one place that refuses a union that holds no case. A property getter may not raise the factory's exception itself (CA1065),
/// so each getter that refuses a default receiver does it through here; the exception and its text are those of <c>CborUnionWire.Uninitialized</c>.
/// </summary>
internal static class UnionRefusal
{
    /// <summary>Raises the error for a union that holds no case.</summary>
    /// <typeparam name="T">The type the caller would have returned.</typeparam>
    /// <param name="unionPath">The union's name.</param>
    /// <returns>Never returns.</returns>
    internal static T Default<T>(string unionPath) => throw CborUnionWire.Uninitialized(unionPath);
}
