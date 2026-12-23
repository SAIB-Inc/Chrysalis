using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Serialization.Utils;

namespace Chrysalis.Codec.Types.Cardano.Core.Certificates;

[CborSerializable]
public partial record RewardAccount(ReadOnlyMemory<byte> Value) : CborRecord
{
    /// <summary>Compares the account bytes, whatever buffer each account was read from.</summary>
    /// <param name="other">The account to compare.</param>
    /// <returns>Whether both accounts hold the same bytes.</returns>
    public virtual bool Equals(RewardAccount? other) => other is not null && ReadOnlyMemoryComparer.Instance.Equals(Value, other.Value);

    /// <summary>Returns a hash of the account bytes.</summary>
    /// <returns>The hash.</returns>
    public override int GetHashCode() => ReadOnlyMemoryComparer.Instance.GetHashCode(Value);
}
