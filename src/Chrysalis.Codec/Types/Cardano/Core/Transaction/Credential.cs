using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Transaction;

[CborSerializable]
[CborList]
public readonly partial record struct Credential : ICborType
{
    [CborOrder(0)] public partial int Type { get; }
    [CborOrder(1)] public partial Hash28 Hash { get; }

    /// <summary>Compares the type and the hash, whatever buffer or encoding each credential was read from; the default value equals only itself.</summary>
    /// <param name="other">The credential to compare.</param>
    /// <returns>Whether both credentials hold the same type and hash.</returns>
    public bool Equals(Credential other) =>
        Raw.IsEmpty ? other.Raw.IsEmpty : !other.Raw.IsEmpty && Type == other.Type && Hash == other.Hash;

    /// <summary>Returns a hash of the type and the hash.</summary>
    /// <returns>The hash; 0 for the default value.</returns>
    public override int GetHashCode() => Raw.IsEmpty ? 0 : HashCode.Combine(Type, Hash);
}
