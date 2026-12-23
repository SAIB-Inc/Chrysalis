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
    }
}
