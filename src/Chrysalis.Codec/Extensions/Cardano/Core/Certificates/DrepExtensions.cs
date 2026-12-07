using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Governance;

namespace Chrysalis.Codec.Extensions.Cardano.Core.Certificates;

/// <summary>
/// Extension methods for <see cref="DRep"/> to access tag and key hash.
/// </summary>
public static class DRepExtensions
{
    /// <summary>
    /// Gets the DRep type tag.
    /// </summary>
    /// <param name="self">The DRep instance.</param>
    /// <returns>The type tag value.</returns>
    public static int Tag(this DRep self) => self switch
    {
        DRepAddrKeyHash dRepAddrKeyHash => dRepAddrKeyHash.Tag,
        DRepScriptHash dRepScriptHash => dRepScriptHash.Tag,
        Abstain abstain => abstain.Tag,
        DRepNoConfidence dRepNoConfidence => dRepNoConfidence.Tag,
        null => throw CborUnionWire.Uninitialized(nameof(DRep))
    };

    /// <summary>
    /// Gets the key hash or script hash of the DRep, if applicable.
    /// </summary>
    /// <param name="self">The DRep instance.</param>
    /// <returns>The key or script hash bytes, or null for abstain/no-confidence.</returns>
    public static Hash28? KeyHash(this DRep self) => self switch
    {
        DRepAddrKeyHash dRepAddrKeyHash => new Hash28(dRepAddrKeyHash.KeyHash.AsSpan()),
        DRepScriptHash dRepScriptHash => new Hash28(dRepScriptHash.ScriptHash.AsSpan()),
        Abstain or DRepNoConfidence or null => null
    };
}
