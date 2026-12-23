using System.Numerics;
using Chrysalis.Plutus.Flat;
using Chrysalis.Plutus.Types;
using Chrysalis.Plutus.VM.EvalTx;
using Xunit;

namespace Chrysalis.Plutus.Test;

/// <summary>
/// Verifies UplcData.ToCbor produces spec-compliant CBOR
/// matching the Cardano node's serialiseData builtin (Plutus Core Spec Appendix B).
/// </summary>
public class CborWriterTests
{
    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes);

    // --- Constructor encoding ---
    // Non-empty fields use indefinite-length arrays (0x9F...0xFF), matching Aiken/Cardano node.
    // Empty fields use definite-length (0x80).

    [Fact]
    public void Constr0_WithInteger_UsesIndefiniteArray()
    {
        // Constr 0 [I 42] → tag 121 + 9F 18 2A FF
        UplcData data = new UplcDataConstr(0, [new UplcDataInteger(42)]);
        byte[] result = data.ToCbor();
        Assert.Equal("D8799F182AFF", Hex(result));
    }

    [Fact]
    public void Constr1_Empty_UsesDefiniteArray()
    {
        // Constr 1 [] → tag 122 + 80
        UplcData data = new UplcDataConstr(1, []);
        byte[] result = data.ToCbor();
        Assert.Equal("D87A80", Hex(result));
    }

    [Fact]
    public void Constr6_UsesTag127()
    {
        // Constr 6 [I 1] → tag 127 + 9F 01 FF
        UplcData data = new UplcDataConstr(6, [new UplcDataInteger(1)]);
        byte[] result = data.ToCbor();
        Assert.Equal("D87F9F01FF", Hex(result));
    }

    [Fact]
    public void Constr7_UsesTag1280()
    {
        // Constr 7 [I 1] → tag 1280 + 9F 01 FF
        UplcData data = new UplcDataConstr(7, [new UplcDataInteger(1)]);
        byte[] result = data.ToCbor();
        Assert.Equal("D905009F01FF", Hex(result));
    }

    [Fact]
    public void Constr200_UsesTag102_WithIndefiniteFields()
    {
        // Constr 200 [B #CAFE] → tag 102 + definite [200, indef [42 CAFE FF]]
        UplcData data = new UplcDataConstr(200, [new UplcDataByteString(new byte[] { 0xCA, 0xFE })]);
        byte[] result = data.ToCbor();
        Assert.Equal("D8668218C89F42CAFEFF", Hex(result));
    }

    // --- List encoding (defaultEncodeList: empty definite 0x80, non-empty indefinite) ---

    [Fact]
    public void EmptyList_UsesDefiniteArray()
    {
        UplcData data = new UplcDataList([]);
        byte[] result = data.ToCbor();
        Assert.Equal("80", Hex(result));
    }

    [Theory]
    [InlineData("820102", "9f0102ff")]
    [InlineData("9f0102ff", "9f0102ff")]
    [InlineData("9fff", "80")]
    [InlineData("d879820102", "d8799f0102ff")]
    [InlineData("d8799f0102ff", "d8799f0102ff")]
    public void ToCborWritesTheNodesFormWhicheverFormWasRead(string inputHex, string expectedHex) =>
        Assert.Equal(Convert.FromHexString(expectedHex), UplcData.FromCbor(Convert.FromHexString(inputHex)).ToCbor());

    [Fact]
    public void FromCborReadsWhatToCborWrites()
    {
        UplcData[] cases =
        [
            new UplcDataConstr(1, [new UplcDataInteger(2)]),
            new UplcDataMap([(new UplcDataInteger(1), new UplcDataByteString(new byte[] { 3 }))]),
            new UplcDataList([new UplcDataInteger(4)]),
            new UplcDataInteger(-5),
            new UplcDataByteString(new byte[] { 6 })
        ];
        foreach (UplcData data in cases)
        {
            UplcData read = UplcData.FromCbor(data.ToCbor());
            Assert.IsType(data.GetType(), read);
            Assert.Equal(data.ToCbor(), read.ToCbor());
        }
    }

    [Fact]
    public void ListOfIntegers_UsesIndefiniteArray()
    {
        UplcData data = new UplcDataList([
            new UplcDataInteger(1),
            new UplcDataInteger(2),
            new UplcDataInteger(3)
        ]);
        byte[] result = data.ToCbor();
        Assert.Equal("9F010203FF", Hex(result));
    }

    // --- Map encoding (definite-length, unchanged) ---

    [Fact]
    public void SingleEntryMap_UsesDefiniteLength()
    {
        UplcData data = new UplcDataMap([(new UplcDataInteger(1), new UplcDataInteger(2))]);
        byte[] result = data.ToCbor();
        Assert.Equal("A10102", Hex(result));
    }

    // --- ByteString encoding ---

    [Fact]
    public void ShortByteString_UsesDefiniteLength()
    {
        UplcData data = new UplcDataByteString(new byte[] { 0xCA, 0xFE });
        byte[] result = data.ToCbor();
        Assert.Equal("42CAFE", Hex(result));
    }

    [Fact]
    public void ByteString64Bytes_UsesDefiniteLength()
    {
        byte[] payload = new byte[64];
        for (int i = 0; i < 64; i++)
        {
            payload[i] = (byte)i;
        }

        UplcData data = new UplcDataByteString(payload);
        byte[] result = data.ToCbor();

        // 58 40 = definite bytestring, length 64; no chunking
        Assert.Equal(2 + 64, result.Length);
        Assert.Equal(0x58, result[0]);
        Assert.Equal(0x40, result[1]);
    }

    [Fact]
    public void ByteString65Bytes_UsesChunkedIndefiniteLength()
    {
        byte[] payload = new byte[65];
        for (int i = 0; i < 65; i++)
        {
            payload[i] = (byte)(i & 0xFF);
        }

        UplcData data = new UplcDataByteString(payload);
        byte[] result = data.ToCbor();

        // 5F (indef) + 5840 <64 bytes> + 41 <1 byte> + FF (break)
        Assert.Equal(1 + 2 + 64 + 1 + 1 + 1, result.Length);
        Assert.Equal(0x5F, result[0]);                 // indefinite start
        Assert.Equal(0x58, result[1]);                 // chunk 1 header
        Assert.Equal(0x40, result[2]);                 // chunk 1 length = 64
        Assert.Equal(0x41, result[3 + 64]);            // chunk 2 header (length 1)
        Assert.Equal(0xFF, result[^1]);                // break
    }

    [Fact]
    public void ByteString77Bytes_ChunkedAs64Plus13()
    {
        byte[] payload = new byte[77];
        for (int i = 0; i < 77; i++)
        {
            payload[i] = (byte)(i & 0xFF);
        }

        UplcData data = new UplcDataByteString(payload);
        byte[] result = data.ToCbor();

        // 5F + 5840 <64 bytes> + 4D <13 bytes> + FF
        Assert.Equal(1 + 2 + 64 + 1 + 13 + 1, result.Length);
        Assert.Equal(0x5F, result[0]);
        Assert.Equal(0x4D, result[3 + 64]);            // 0x4D = major 2, length 13
        Assert.Equal(0xFF, result[^1]);
    }

    [Fact]
    public void ByteString128Bytes_ChunkedAs64Plus64()
    {
        byte[] payload = new byte[128];
        for (int i = 0; i < 128; i++)
        {
            payload[i] = (byte)(i & 0xFF);
        }

        UplcData data = new UplcDataByteString(payload);
        byte[] result = data.ToCbor();

        // 5F + 5840 <64 bytes> + 5840 <64 bytes> + FF
        Assert.Equal(1 + 2 + 64 + 2 + 64 + 1, result.Length);
        Assert.Equal(0x5F, result[0]);
        Assert.Equal(0x58, result[1 + 2 + 64]);       // second chunk header
        Assert.Equal(0x40, result[1 + 2 + 64 + 1]);   // second chunk length = 64
        Assert.Equal(0xFF, result[^1]);
    }

    // --- Integer encoding (unchanged, verify still correct) ---

    [Fact]
    public void SmallInteger()
    {
        UplcData data = new UplcDataInteger(0);
        Assert.Equal("00", Hex(data.ToCbor()));
    }

    [Fact]
    public void NegativeInteger()
    {
        UplcData data = new UplcDataInteger(-1);
        Assert.Equal("20", Hex(data.ToCbor()));
    }

    // --- Example: Constr 0 [I 42], one integer field in an indefinite array ---

    [Fact]
    public void SpecExample_Constr0_I42()
    {
        // Non-empty: D8 79 9F 18 2A FF (indefinite array, matching Aiken)
        UplcData data = new UplcDataConstr(0, [new UplcDataInteger(42)]);
        byte[] result = data.ToCbor();
        Assert.Equal("D8799F182AFF", Hex(result));
    }

    public static TheoryData<string, byte[]?, BigInteger?, byte[]> SerialiseCases()
    {
        TheoryData<string, byte[]?, BigInteger?, byte[]> cases = [];
        int fixtureCount = 0;
        foreach (NodeBudgetTests.SerialiseCase entry in NodeBudgetTests.Fixture.Serialise)
        {
            cases.Add(entry.Id, entry.Flat, null, entry.Bytes);
            fixtureCount++;
        }
        Assert.Equal(89, fixtureCount);
        // Source rows from PlutusCore/Data.hs:149-160 and cborg Write.hs:150-177,678-689.
        cases.Add("source:Constr(-1)[]", null, -BigInteger.One, Convert.FromHexString("d866822080"));
        cases.Add("source:Constr(2^64)[]", null, BigInteger.One << 64, Convert.FromHexString("d86682c24901000000000000000080"));
        cases.Add("source:Constr(2^512)[]", null, BigInteger.One << 512, Convert.FromHexString("d86682c2584101" + new string('0', 128) + "80"));
        return cases;
    }

    [Theory]
    [MemberData(nameof(SerialiseCases))]
    public void SerialiseDataWritesTheNodesBytes(string id, byte[]? flat, BigInteger? sourceTag, byte[] expected)
    {
        _ = id;
        byte[] actual;
        if (flat is not null)
        {
            Term<DeBruijn> applied = new ApplyTerm<DeBruijn>(
                FlatDecoder.DecodeProgram(flat).Term,
                new ConstTerm<DeBruijn>(new DataConstant(new UplcDataConstr(0, []))));
            (Term<DeBruijn> result, _) = Evaluator.EvaluateTerm(applied);
            actual = Assert.IsType<ByteStringConstant>(Assert.IsType<ConstTerm<DeBruijn>>(result).Value).Value.ToArray();
        }
        else
        {
            actual = new UplcDataConstr(sourceTag!.Value, []).ToCbor();
        }
        Assert.Equal(expected, actual);
    }

    private static byte[] PlutusScript()
    {
        using MemoryStream stream = (MemoryStream)Golden.Open("g1/auction_1-1.flat");
        return stream.ToArray();
    }

    [Fact]
    public void FlatConstantsUseTheNodesForm()
    {
        byte[] plutus = PlutusScript();
        Assert.Equal(plutus, FlatEncoder.EncodeProgram(FlatDecoder.DecodeProgram(plutus)));
    }

    [Fact]
    public void ApplyParameterWritesPlutusBytes()
    {
        byte[] plutus = PlutusScript();
        Program<DeBruijn> decoded = FlatDecoder.DecodeProgram(plutus);
        ApplyTerm<DeBruijn> outer = Assert.IsType<ApplyTerm<DeBruijn>>(decoded.Term);
        UplcData parameter = Assert.IsType<DataConstant>(Assert.IsType<ConstTerm<DeBruijn>>(outer.Argument).Value).Value;
        byte[] input = FlatEncoder.EncodeProgram(new(decoded.Version, outer.Function));

        Assert.Equal(plutus, ScriptApplicator.ApplyParameter(input, parameter.ToCbor()));
        Assert.Equal(
            ScriptApplicator.ApplyParameter(input, Convert.FromHexString("9F0102FF")),
            ScriptApplicator.ApplyParameter(input, Convert.FromHexString("820102")));
    }
}
