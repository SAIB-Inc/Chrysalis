using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Governance;

[CborSerializable]
[CborList]
public readonly partial record struct Voter : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Hash28 Hash { get; }

    /// <summary>Compares the tag and the hash, whatever buffer or encoding each voter was read from; the default value equals only itself.</summary>
    /// <param name="other">The voter to compare.</param>
    /// <returns>Whether both voters hold the same tag and hash.</returns>
    public bool Equals(Voter other) =>
        Raw.IsEmpty ? other.Raw.IsEmpty : !other.Raw.IsEmpty && Tag == other.Tag && Hash == other.Hash;

    /// <summary>Returns a hash of the tag and the hash.</summary>
    /// <returns>The hash; 0 for the default value.</returns>
    public override int GetHashCode() => Raw.IsEmpty ? 0 : HashCode.Combine(Tag, Hash);
}
