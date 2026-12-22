// Contains code adapted from Chaos.NaCl (public domain); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
namespace Chrysalis.Crypto.Internal.Ed25519Ref10;

internal static partial class FieldOperations
{
    internal static void fe_1(out FieldElement h)
    {
        h = default;
        h.x0 = 1;
    }
}
