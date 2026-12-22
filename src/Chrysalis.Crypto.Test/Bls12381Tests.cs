using System.Numerics;
using Chrysalis.Crypto.Bls12381;
using Bls = Chrysalis.Crypto.Bls12381.Bls12381;

namespace Chrysalis.Crypto.Test;

public sealed class Bls12381Tests
{
    private static readonly byte[] G1Generator = Convert.FromHexString("97f1d3a73197d7942695638c4fa9ac0fc3688c4f9774b905a14e3a3f171bac586c55e83ff97a1aeffb3af00adb22c6bb");

    private static readonly byte[] G2Generator = Convert.FromHexString("93e02b6052719f607dacd3a088274f65596bd0d09920b61ab5da61bbdc7f5049334cf11213945d57e5ac7d055d042b7e024aa2b2f08f0a91260805272dc51051c6e47ad4fa403b02b4510b647ae3d1770bac0326a805bbefd48056c8c121bdb8");

    [Fact]
    public void MillerLoop_IdentityOperand_GivesGtOne()
    {
        byte[] g1Infinity = [0xC0, .. new byte[47]];
        byte[] g2Infinity = [0xC0, .. new byte[95]];

        Assert.True(Bls.FinalVerify(Bls.MillerLoop(g1Infinity, G2Generator), Bls.MillerLoop(G1Generator, g2Infinity)));
        Assert.Equal(Fp12.ToBytes(Fp12.ONE), Bls.MillerLoop(g1Infinity, G2Generator));
    }

    [Fact]
    public void G1Uncompress_XAtOrAboveP_Throws()
    {
        byte[] bytes = AddPAt(FirstWithRoomForP(k => PointG1.Uncompress(G1Generator).Multiply(k).Compress()), 0);

        _ = Assert.Throws<ArgumentException>(() => PointG1.Uncompress(bytes));
    }

    [Fact]
    public void G2Uncompress_X1AtOrAboveP_Throws()
    {
        byte[] bytes = AddPAt(FirstWithRoomForP(k => PointG2.Uncompress(G2Generator).Multiply(k).Compress()), 0);

        _ = Assert.Throws<ArgumentException>(() => PointG2.Uncompress(bytes));
    }

    [Fact]
    public void G2Uncompress_X0AtOrAboveP_Throws()
    {
        byte[] bytes = AddPAt(G2Generator, 48);

        _ = Assert.Throws<ArgumentException>(() => PointG2.Uncompress(bytes));
    }

    [Fact]
    public void G1Add_96ByteOffCurvePoint_Throws()
    {
        byte[] one = FpUtils.NumberToBytesBE(BigInteger.One, 48);
        byte[] point = [.. one, .. one];

        _ = Assert.Throws<ArgumentException>(() => Bls.G1Add(point, point));
    }

    [Fact]
    public void G1Add_96ByteInfinityForm_Throws()
    {
        byte[] point = [0x40, .. new byte[95]];

        _ = Assert.Throws<ArgumentException>(() => Bls.G1Add(point, point));
    }

    [Fact]
    public void G2Add_192ByteOffCurvePoint_Throws()
    {
        byte[] one = FpUtils.NumberToBytesBE(BigInteger.One, 48);
        byte[] point = [.. one, .. one, .. one, .. one];

        _ = Assert.Throws<ArgumentException>(() => Bls.G2Add(point, point));
    }

    [Fact]
    public void IsogenyMapG2_AtDenominatorRoot_GivesIdentity()
    {
        // The G2 xDen is (x + 6 - 6u)^2, so -6 + 6u is a root of it and of yDen.
        Fp2Element root = Fp2.Create(Fp.Neg(6), 6);

        (Fp2Element x, Fp2Element y) = HashToCurve.ApplyIsogenyMapG2(root, Fp2.ONE);

        Assert.Equal(Fp2.ZERO, x);
        Assert.Equal(Fp2.ZERO, y);
        Assert.True(PointG2.FromAffine(x, y).Is0());
    }

    [Fact]
    public void MultiplyUnsafe_G1_MultipleOfN_IsZero()
    {
        Assert.True(PointG1.Uncompress(G1Generator).MultiplyUnsafe(PointG1.N).Is0());
    }

    [Fact]
    public void MultiplyUnsafe_G2_MultipleOfN_IsZero()
    {
        Assert.True(PointG2.Uncompress(G2Generator).MultiplyUnsafe(PointG2.N).Is0());
    }

    [Fact]
    public void ScalarMul_OrderAndTwiceOrder_GiveInfinity()
    {
        byte[] g1Infinity = [0xC0, .. new byte[47]];
        byte[] g2Infinity = [0xC0, .. new byte[95]];

        Assert.Equal(g1Infinity, Bls.G1ScalarMul(PointG1.N, G1Generator));
        Assert.Equal(g1Infinity, Bls.G1ScalarMul(2 * PointG1.N, G1Generator));
        Assert.Equal(g2Infinity, Bls.G2ScalarMul(PointG2.N, G2Generator));
        Assert.Equal(g2Infinity, Bls.G2ScalarMul(2 * PointG2.N, G2Generator));
    }

    // The first of the multiples 1 to 64 of the generator whose x, with p added, still fits under the three flag bits.
    private static byte[] FirstWithRoomForP(Func<int, byte[]> multiple) =>
        Enumerable.Range(1, 64).Select(multiple).First(c => (AddPAt(c, 0)[0] & 0xE0) == (c[0] & 0xE0));

    // Adds p to the 48-byte big-endian number at offset; the flag bits of a compressed point ride along.
    private static byte[] AddPAt(byte[] compressed, int offset)
    {
        byte[] result = [.. compressed];
        BigInteger sum = FpUtils.BytesToNumberBE(compressed.AsSpan(offset, 48)) + Fp.P;
        FpUtils.NumberToBytesBE(sum, 48).CopyTo(result, offset);
        return result;
    }
}
