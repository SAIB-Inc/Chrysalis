// Contains code adapted from Chaos.NaCl (public domain); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
namespace Chrysalis.Crypto.Internal.Ed25519Ref10;

internal static partial class GroupOperations
{
    public static void ge_tobytes(Span<byte> s, ref GroupElementP2 h)
    {
        FieldElement recip;
        FieldElement x;
        FieldElement y;

        FieldOperations.fe_invert(out recip, ref h.Z);
        FieldOperations.fe_mul(out x, ref h.X, ref recip);
        FieldOperations.fe_mul(out y, ref h.Y, ref recip);
        FieldOperations.fe_tobytes(s, ref y);
        s[31] ^= (byte)(FieldOperations.fe_isnegative(ref x) << 7);
    }
}