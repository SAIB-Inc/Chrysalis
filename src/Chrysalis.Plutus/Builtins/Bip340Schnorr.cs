using Org.BouncyCastle.Asn1.X9;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.EC;
using Org.BouncyCastle.Math.EC;
using BcBigInteger = Org.BouncyCastle.Math.BigInteger;

namespace Chrysalis.Plutus.Builtins;

/// <summary>
/// BIP-340 Schnorr signature verification for secp256k1.
/// Pure managed implementation using BouncyCastle EC primitives.
/// </summary>
internal static class Bip340Schnorr
{
    internal static readonly X9ECParameters Curve =
        CustomNamedCurves.GetByName("secp256k1");

    private static readonly BcBigInteger P =
        Curve.Curve.Field.Characteristic;

    private static readonly BcBigInteger N = Curve.N;

    internal static bool Verify(
        ReadOnlySpan<byte> pubKeyX,
        ReadOnlySpan<byte> message,
        ReadOnlySpan<byte> signature)
    {
        // Step 1: Parse public key x-coordinate and lift to point
        ECPoint point;
        try
        {
            point = Curve.Curve.DecodePoint([0x02, .. pubKeyX]);
        }
        catch
        {
            throw new Cek.EvaluationException(
                "verifySchnorrSecp256k1Signature: invalid public key");
        }

        // Step 2: Parse signature (r, s)
        BcBigInteger r = new(1, signature[..32].ToArray());
        BcBigInteger s = new(1, signature[32..].ToArray());

        if (r.CompareTo(P) >= 0 || s.CompareTo(N) >= 0)
        {
            return false;
        }

        // Step 3: Compute e = tagged_hash("BIP0340/challenge", r || pk || msg) mod n
        byte[] eBytes = TaggedHash("BIP0340/challenge",
            signature[..32].ToArray(), pubKeyX.ToArray(), message.ToArray());
        BcBigInteger e = new BcBigInteger(1, eBytes).Mod(N);

        // Step 4: Compute R = s*G - e*P
        ECPoint sG = Curve.G.Multiply(s);
        ECPoint eP = point.Multiply(e);
        ECPoint rPoint = sG.Add(eP.Negate()).Normalize();

        if (rPoint.IsInfinity)
        {
            return false;
        }

        // Step 5: Verify R.y is even and R.x == r
        return !rPoint.AffineYCoord.ToBigInteger().TestBit(0)
            && rPoint.AffineXCoord.ToBigInteger().Equals(r);
    }

    private static byte[] TaggedHash(string tag, params byte[][] parts)
    {
        byte[] tagBytes = System.Text.Encoding.UTF8.GetBytes(tag);
        Sha256Digest sha = new();

        // tag_hash = SHA256(tag)
        byte[] tagHash = new byte[32];
        sha.BlockUpdate(tagBytes, 0, tagBytes.Length);
        _ = sha.DoFinal(tagHash, 0);

        // tagged_hash = SHA256(tag_hash || tag_hash || data...)
        sha.Reset();
        sha.BlockUpdate(tagHash, 0, 32);
        sha.BlockUpdate(tagHash, 0, 32);
        foreach (byte[] part in parts)
        {
            sha.BlockUpdate(part, 0, part.Length);
        }

        byte[] result = new byte[32];
        _ = sha.DoFinal(result, 0);
        return result;
    }
}
