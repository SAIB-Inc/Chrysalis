using System.Numerics;
using Chrysalis.Crypto.Bls12381;
using Bls = Chrysalis.Crypto.Bls12381.Bls12381;

namespace Chrysalis.Crypto.Test;

public sealed class Bls12381Tests
{
    [Fact]
    public void MillerLoop_IdentityOperand_GivesGtOne()
    {
        byte[] g1Infinity = [0xC0, .. new byte[47]];
        byte[] g2Infinity = [0xC0, .. new byte[95]];
        byte[] g1Generator = PointG1.BASE.Compress();
        byte[] g2Generator = PointG2.BASE.Compress();

        Assert.True(Bls.FinalVerify(Bls.MillerLoop(g1Infinity, g2Generator), Bls.MillerLoop(g1Generator, g2Infinity)));
        Assert.Equal(Fp12.ToBytes(Fp12.ONE), Bls.MillerLoop(g1Infinity, g2Generator));
    }

    [Fact]
    public void G1Uncompress_XAtOrAboveP_Throws()
    {
        byte[] bytes = AddPAt(FirstWithRoomForP(k => PointG1.BASE.Multiply(k).Compress()), 0);

        _ = Assert.Throws<ArgumentException>(() => PointG1.Uncompress(bytes));
    }

    [Fact]
    public void G2Uncompress_X1AtOrAboveP_Throws()
    {
        byte[] bytes = AddPAt(FirstWithRoomForP(k => PointG2.BASE.Multiply(k).Compress()), 0);

        _ = Assert.Throws<ArgumentException>(() => PointG2.Uncompress(bytes));
    }

    [Fact]
    public void G2Uncompress_X0AtOrAboveP_Throws()
    {
        byte[] bytes = AddPAt(PointG2.BASE.Compress(), 48);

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

    // The first of the multiples 1 to 64 of BASE whose x, with p added, still fits under the three flag bits.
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
