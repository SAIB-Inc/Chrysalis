using System.Numerics;
using System.Text;
using Chrysalis.Crypto.Bls12381;
using Bls = Chrysalis.Crypto.Bls12381.Bls12381;

namespace Chrysalis.Crypto.Test;

public sealed class Bls12381Tests
{
    private static readonly byte[] G1Generator = Convert.FromHexString("97f1d3a73197d7942695638c4fa9ac0fc3688c4f9774b905a14e3a3f171bac586c55e83ff97a1aeffb3af00adb22c6bb");

    private static readonly byte[] G2Generator = Convert.FromHexString("93e02b6052719f607dacd3a088274f65596bd0d09920b61ab5da61bbdc7f5049334cf11213945d57e5ac7d055d042b7e024aa2b2f08f0a91260805272dc51051c6e47ad4fa403b02b4510b647ae3d1770bac0326a805bbefd48056c8c121bdb8");

    // Test-only vectors: the domain separation tags of RFC 9380 Appendix J.9.1 and J.10.1.
    private static readonly byte[] G1Dst = Encoding.ASCII.GetBytes("QUUX-V01-CS02-with-BLS12381G1_XMD:SHA-256_SSWU_RO_");

    private static readonly byte[] G2Dst = Encoding.ASCII.GetBytes("QUUX-V01-CS02-with-BLS12381G2_XMD:SHA-256_SSWU_RO_");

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
    public void MultiplyUnsafe_G1_MultipleOfN_IsZero() =>
        Assert.True(PointG1.Uncompress(G1Generator).MultiplyUnsafe(PointG1.N).Is0());

    [Fact]
    public void MultiplyUnsafe_G2_MultipleOfN_IsZero() =>
        Assert.True(PointG2.Uncompress(G2Generator).MultiplyUnsafe(PointG2.N).Is0());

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

    // Test-only vectors: RFC 9380 Appendix J.9.1 (BLS12381G1_XMD:SHA-256_SSWU_RO_), P.x and P.y for the messages "" and "abc".
    [Theory]
    [InlineData("", "052926add2207b76ca4fa57a8734416c8dc95e24501772c814278700eed6d1e4e8cf62d9c09db0fac349612b759e79a1", "08ba738453bfed09cb546dbb0783dbb3a5f1f566ed67bb6be0e8c67e2e81a4cc68ee29813bb7994998f3eae0c9c6a265")]
    [InlineData("abc", "03567bc5ef9c690c2ab2ecdf6a96ef1c139cc0b2f284dca0a9a7943388a49a3aee664ba5379a7655d3c68900be2f6903", "0b9c15f3fe6e5cf4211f346271d7b01c8f3b28be689c8429c85b67af215533311f0b8dfaaa154fa6b88176c229f2885d")]
    public void G1HashToGroup_Rfc9380Vectors_GiveThePublishedPoint(string msg, string x, string y)
    {
        AffineG1 expected = new(ToNumber(x), ToNumber(y));

        Assert.Equal(expected, PointG1.Uncompress(Bls.G1HashToGroup(Encoding.ASCII.GetBytes(msg), G1Dst)).ToAffine());
    }

    // Test-only vectors: RFC 9380 Appendix J.10.1 (BLS12381G2_XMD:SHA-256_SSWU_RO_), P.x and P.y for the messages "" and "abc".
    // The RFC writes each coordinate as c0 + I * c1: x0 and y0 are the c0 parts, x1 and y1 the c1 parts.
    [Theory]
    [InlineData("", "0141ebfbdca40eb85b87142e130ab689c673cf60f1a3e98d69335266f30d9b8d4ac44c1038e9dcdd5393faf5c41fb78a", "05cb8437535e20ecffaef7752baddf98034139c38452458baeefab379ba13dff5bf5dd71b72418717047f5b0f37da03d", "0503921d7f6a12805e72940b963c0cf3471c7b2a524950ca195d11062ee75ec076daf2d4bc358c4b190c0c98064fdd92", "12424ac32561493f3fe3c260708a12b7c620e7be00099a974e259ddc7d1f6395c3c811cdd19f1e8dbf3e9ecfdcbab8d6")]
    [InlineData("abc", "02c2d18e033b960562aae3cab37a27ce00d80ccd5ba4b7fe0e7a210245129dbec7780ccc7954725f4168aff2787776e6", "139cddbccdc5e91b9623efd38c49f81a6f83f175e80b06fc374de9eb4b41dfe4ca3a230ed250fbe3a2acf73a41177fd8", "1787327b68159716a37440985269cf584bcb1e621d3a7202be6ea05c4cfe244aeb197642555a0645fb87bf7466b2ba48", "00aa65dae3c8d732d10ecd2c50f8a1baf3001578f71c694e03866e9f3d49ac1e1ce70dd94a733534f106d4cec0eddd16")]
    public void G2HashToGroup_Rfc9380Vectors_GiveThePublishedPoint(string msg, string x0, string x1, string y0, string y1)
    {
        AffineG2 expected = new(Fp2.Create(ToNumber(x0), ToNumber(x1)), Fp2.Create(ToNumber(y0), ToNumber(y1)));

        Assert.Equal(expected, PointG2.Uncompress(Bls.G2HashToGroup(Encoding.ASCII.GetBytes(msg), G2Dst)).ToAffine());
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

    private static BigInteger ToNumber(string hex) => FpUtils.BytesToNumberBE(Convert.FromHexString(hex));
}
