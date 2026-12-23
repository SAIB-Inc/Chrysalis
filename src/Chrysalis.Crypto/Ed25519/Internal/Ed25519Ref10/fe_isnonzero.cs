// Contains code adapted from Chaos.NaCl (public domain); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
namespace Chrysalis.Crypto.Internal.Ed25519Ref10;

internal static partial class FieldOperations
{
    // Returns 0 if f is zero and 1 otherwise.
    internal static int fe_isnonzero(ref FieldElement f)
    {
        FieldElement fr;
        fe_reduce(out fr, ref f);
        int differentBits = 0;
        differentBits |= fr.x0;
        differentBits |= fr.x1;
        differentBits |= fr.x2;
        differentBits |= fr.x3;
        differentBits |= fr.x4;
        differentBits |= fr.x5;
        differentBits |= fr.x6;
        differentBits |= fr.x7;
        differentBits |= fr.x8;
        differentBits |= fr.x9;
        return (int)((unchecked((uint)differentBits - 1) >> 31) ^ 1);
    }
}