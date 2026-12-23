using System.Numerics;
using Chrysalis.Plutus.Cbor;
using Chrysalis.Plutus.Types;
using Xunit;

namespace Chrysalis.Plutus.Test;

public sealed class CborReaderTests
{
    [Theory]
    [InlineData("")]
    [InlineData("d8")]
    [InlineData("1a0001")]
    [InlineData("5805aabb")]
    [InlineData("9bffffffffffffffff")]
    [InlineData("9f01")]
    [InlineData("a101")]
    [InlineData("bf01ff")]
    [InlineData("5f00ff")]
    [InlineData("c200")]
    [InlineData("d866822080")]
    [InlineData("d879a0")]
    [InlineData("d87900")]
    [InlineData("d86683008000")]
    [InlineData("d8669f008000ff")]
    public void CborReaderRefusesWhatTheNodeRefuses(string hex) =>
        _ = Assert.Throws<InvalidOperationException>(() => CborReader.DecodePlutusData(Convert.FromHexString(hex)));

    public static TheoryData<string, byte[], UplcData> ValidCases()
    {
        byte[] sixtyFour = [.. Enumerable.Range(0, 64).Select(i => (byte)i)];
        byte[] definite64 = [0x58, 0x40, .. sixtyFour];
        BigInteger pow520Minus1 = (BigInteger.One << 520) - 1;
        return new()
        {
            { "tag 102 indefinite outer", Convert.FromHexString("d8669f0080ff"), new UplcDataConstr(0, []) },
            { "chunked small bignum", Convert.FromHexString("c25f41014102ff"), new UplcDataInteger(258) },
            { "64-byte definite byte string", definite64, new UplcDataByteString(sixtyFour) },
            { "65-byte chunked bignum", Convert.FromHexString("c25f5840" + new string('f', 128) + "41ffff"), new UplcDataInteger(pow520Minus1) },
            { "writer round-trip 65-byte bignum", CborWriter.EncodePlutusData(new UplcDataInteger(pow520Minus1)), new UplcDataInteger(pow520Minus1) }
        };
    }

    [Theory]
    [MemberData(nameof(ValidCases))]
    public void CborReaderReadsWhatTheNodeReads(string name, byte[] input, UplcData expected)
    {
        _ = name;
        ArgumentNullException.ThrowIfNull(expected);
        UplcData actual = CborReader.DecodePlutusData(input);
        switch (expected)
        {
            case UplcDataConstr ec:
                UplcDataConstr ac = Assert.IsType<UplcDataConstr>(actual);
                Assert.Equal(ec.Tag, ac.Tag);
                Assert.Equal(ec.Fields, ac.Fields);
                break;
            case UplcDataInteger ei:
                Assert.Equal(ei.Value, Assert.IsType<UplcDataInteger>(actual).Value);
                break;
            case UplcDataByteString eb:
                Assert.Equal(eb.Value.ToArray(), Assert.IsType<UplcDataByteString>(actual).Value.ToArray());
                break;
            default:
                Assert.Fail($"Unexpected case type {expected.GetType().Name}");
                break;
        }
    }
}
