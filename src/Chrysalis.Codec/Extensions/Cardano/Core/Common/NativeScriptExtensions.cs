using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using CNativeScript = Chrysalis.Codec.Types.Cardano.Core.Scripts.NativeScript;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for <see cref="CNativeScript"/> to access script properties across types.
/// </summary>
public static class NativeScriptExtensions
{
    /// <summary>
    /// Native script accessors across kinds.
    /// </summary>
    /// <param name="self">The native script instance.</param>
    extension(CNativeScript self)
    {
        /// <summary>
        /// Gets the script type tag.
        /// </summary>
        /// <value>The type tag value.</value>
        public int Tag => self switch
        {
            ScriptPubKey scriptPubKey => scriptPubKey.Tag,
            ScriptAll scriptAll => scriptAll.Tag,
            ScriptAny scriptAny => scriptAny.Tag,
            ScriptNOfK scriptNOfK => scriptNOfK.Tag,
            InvalidBefore invalidBefore => invalidBefore.Tag,
            InvalidHereafter invalidHereAfter => invalidHereAfter.Tag,
            RequireGuard requireGuard => requireGuard.Tag,
            null => UnionRefusal.Default<int>(nameof(NativeScript))
        };

        /// <summary>
        /// Gets the address key hash for a ScriptPubKey script.
        /// </summary>
        /// <value>The address key hash bytes.</value>
        public KeyHash KeyHash => self switch
        {
            ScriptPubKey scriptPubKey => scriptPubKey.KeyHash,
            _ => throw new NotSupportedException("KeyHash is defined only for a ScriptPubKey script.")
        };

        /// <summary>
        /// Gets the child scripts from a multi-script (All, Any, or NOfK).
        /// </summary>
        /// <value>The child scripts.</value>
        public CborList<CNativeScript> Scripts => self switch
        {
            ScriptAll scripts => scripts.Scripts,
            ScriptAny scripts => scripts.Scripts,
            ScriptNOfK scripts => scripts.Scripts,
            _ => []
        };

        /// <summary>
        /// Gets the required signature count for a ScriptNOfK script.
        /// </summary>
        /// <value>The required count N.</value>
        public long N => self switch
        {
            ScriptNOfK scriptNOfK => scriptNOfK.N,
            _ => throw new NotSupportedException("N is defined only for a ScriptNOfK script.")
        };

        /// <summary>
        /// Gets the slot number for time-lock scripts (InvalidBefore or InvalidHereafter).
        /// </summary>
        /// <value>The slot number.</value>
        public ulong Slot => self switch
        {
            InvalidBefore invalidBefore => invalidBefore.Slot,
            InvalidHereafter invalidHereAfter => invalidHereAfter.Slot,
            _ => throw new NotSupportedException("Slot is defined only for an InvalidBefore or InvalidHereafter script.")
        };
    }
}
