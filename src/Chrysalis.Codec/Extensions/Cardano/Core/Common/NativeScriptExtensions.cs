using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using CNativeScript = Chrysalis.Codec.Types.Cardano.Core.Scripts.NativeScript;

namespace Chrysalis.Codec.Extensions.Cardano.Core.Common;

/// <summary>
/// Extension methods for <see cref="CNativeScript"/> to access script properties across types.
/// </summary>
public static class NativeScriptExtensions
{
    /// <summary>
    /// Gets the script type tag.
    /// </summary>
    /// <param name="self">The native script instance.</param>
    /// <returns>The type tag value.</returns>
    public static int Tag(this CNativeScript self) => self switch
    {
        ScriptPubKey scriptPubKey => scriptPubKey.Tag,
        ScriptAll scriptAll => scriptAll.Tag,
        ScriptAny scriptAny => scriptAny.Tag,
        ScriptNOfK scriptNOfK => scriptNOfK.Tag,
        InvalidBefore invalidBefore => invalidBefore.Tag,
        InvalidHereafter invalidHereAfter => invalidHereAfter.Tag,
        RequireGuard requireGuard => requireGuard.Tag,
        null => throw CborUnionWire.Uninitialized(nameof(NativeScript))
    };

    /// <summary>
    /// Gets the address key hash for a ScriptPubKey script.
    /// </summary>
    /// <param name="self">The native script instance.</param>
    /// <returns>The address key hash bytes.</returns>
    public static KeyHash AddressKeyHash(this CNativeScript self) => self switch
    {
        ScriptPubKey scriptPubKey => scriptPubKey.KeyHash,
        _ => throw new NotSupportedException()
    };

    /// <summary>
    /// Gets the child scripts from a multi-script (All, Any, or NOfK).
    /// </summary>
    /// <param name="self">The native script instance.</param>
    /// <returns>The child scripts.</returns>
    public static IEnumerable<CNativeScript> Scripts(this CNativeScript self) => self switch
    {
        ScriptAll scripts => scripts.Scripts,
        ScriptAny scripts => scripts.Scripts,
        ScriptNOfK scripts => scripts.Scripts,
        _ => []
    };

    /// <summary>
    /// Gets the required signature count for a ScriptNOfK script.
    /// </summary>
    /// <param name="self">The native script instance.</param>
    /// <returns>The required count N.</returns>
    public static long N(this CNativeScript self) => self switch
    {
        ScriptNOfK scriptNOfK => scriptNOfK.N,
        _ => throw new NotSupportedException()
    };

    /// <summary>
    /// Gets the slot number for time-lock scripts (InvalidBefore or InvalidHereafter).
    /// </summary>
    /// <param name="self">The native script instance.</param>
    /// <returns>The slot number.</returns>
    public static ulong Slot(this CNativeScript self) => self switch
    {
        InvalidBefore invalidBefore => invalidBefore.Slot,
        InvalidHereafter invalidHereAfter => invalidHereAfter.Slot,
        _ => throw new NotSupportedException()
    };
}
