using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Governance;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for <see cref="DRep"/> to access tag and key hash.
/// </summary>
public static class DRepExtensions
{
    /// <summary>
    /// DRep accessors across kinds.
    /// </summary>
    /// <param name="self">The DRep instance.</param>
    extension(DRep self)
    {
        /// <summary>
        /// Gets the DRep type tag.
        /// </summary>
        /// <value>The type tag value.</value>
        public int Tag => self switch
        {
            DRepAddrKeyHash dRepAddrKeyHash => dRepAddrKeyHash.Tag,
            DRepScriptHash dRepScriptHash => dRepScriptHash.Tag,
            Abstain abstain => abstain.Tag,
            DRepNoConfidence dRepNoConfidence => dRepNoConfidence.Tag,
            null => UnionRefusal.Default<int>(nameof(DRep))
        };

        /// <summary>
        /// Gets the key hash or script hash of the DRep, if applicable.
        /// </summary>
        /// <value>The key or script hash bytes, or null for abstain/no-confidence.</value>
        public Hash28? KeyHash => self switch
        {
            DRepAddrKeyHash dRepAddrKeyHash => new Hash28(dRepAddrKeyHash.KeyHash.AsSpan()),
            DRepScriptHash dRepScriptHash => new Hash28(dRepScriptHash.ScriptHash.AsSpan()),
            Abstain or DRepNoConfidence or null => null
        };
    }
}
