using System.Numerics;
using Chrysalis.Plutus.Flat;
using Chrysalis.Plutus.Text;
using Chrysalis.Plutus.Types;
using Chrysalis.Plutus.VM.EvalTx;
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
        _ = Assert.Throws<InvalidOperationException>(() => UplcData.FromCbor(Convert.FromHexString(hex)));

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
            { "writer round-trip 65-byte bignum", new UplcDataInteger(pow520Minus1).ToCbor(), new UplcDataInteger(pow520Minus1) }
        };
    }

    [Theory]
    [MemberData(nameof(ValidCases))]
    public void CborReaderReadsWhatTheNodeReads(string name, byte[] input, UplcData expected)
    {
        _ = name;
        ArgumentNullException.ThrowIfNull(expected);
        UplcData actual = UplcData.FromCbor(input);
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

    // Two items joined, or a slice longer than its item: every entry a caller hands data to refuses the bytes after the item.
    [Theory]
    [InlineData("0102", 1)]
    [InlineData("00ff", 1)]
    [InlineData("d8798000", 3)]
    [InlineData("9f01ff9f02ff", 3)]
    public void EveryEntryRefusesBytesAfterTheDataItem(string hex, int itemLength)
    {
        byte[] cbor = Convert.FromHexString(hex);
        byte[] item = cbor[..itemLength];
        byte[] script = FlatEncoder.EncodeProgram(UplcParser.NameToDeBruijn(UplcParser.Parse("(program 1.1.0 (lam context (con unit ())))")));

        _ = UplcData.FromCbor(item);
        _ = ScriptApplicator.ApplyParameter(script, item);
        _ = Evaluator.EvaluateScript(script, [item], 3, 11);
        _ = Assert.Throws<InvalidOperationException>(() => UplcData.FromCbor(cbor));
        _ = Assert.Throws<InvalidOperationException>(() => ScriptApplicator.ApplyParameter(script, cbor));
        _ = Assert.Throws<InvalidOperationException>(() => Evaluator.EvaluateScript(script, [cbor], 3, 11));
    }

    // The second form holds the same data written another way; the third differs in one leaf.
    [Theory]
    [InlineData("43cafe00", "5f42cafe4100ff", "43cafe01")]
    [InlineData("820102", "9f0102ff", "9f0103ff")]
    [InlineData("a2014101024102", "bf014101024102ff", "a2014101024103")]
    [InlineData("d87982014100", "d8799f014100ff", "d87a82014100")]
    [InlineData("c249010000000000000000", "c25f4101480000000000000000ff", "c249010000000000000001")]
    public void DataReadFromTwoBuffersIsEqualAndHashesAlike(string hex, string sameData, string otherData)
    {
        UplcData first = UplcData.FromCbor(Convert.FromHexString(hex));
        UplcData again = UplcData.FromCbor(Convert.FromHexString(hex));
        UplcData otherForm = UplcData.FromCbor(Convert.FromHexString(sameData));

        Assert.Equal(first, again);
        Assert.Equal(first, otherForm);
        Assert.Equal(first.GetHashCode(), again.GetHashCode());
        Assert.Equal(first.GetHashCode(), otherForm.GetHashCode());
        Assert.NotEqual(first, UplcData.FromCbor(Convert.FromHexString(otherData)));
    }
}
