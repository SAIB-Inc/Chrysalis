using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Test;

public class WireEdgeCaseTests
{
    private static readonly string Id28 = new('A', 56);
    private static readonly string Id32 = new('A', 64);
    private static readonly string Id32B = new('B', 64);

    [Theory]
    [InlineData("01")]
    [InlineData("1BFFFFFFFFFFFFFFFF")]
    [InlineData("20")]
    [InlineData("3B7FFFFFFFFFFFFFFF")]
    [InlineData("3BFFFFFFFFFFFFFFFF")]
    [InlineData("C24101")]
    [InlineData("C34101")]
    [InlineData("D87980")]
    [InlineData("D87A8101")]
    [InlineData("D9050080")]
    [InlineData("D86682188080")]
    [InlineData("815F4101FF")]
    public void ValidPlutusDataDoesNotThrowDuringDispatch(string hex)
    {
        byte[] raw = Convert.FromHexString(hex);
        int thread = Environment.CurrentManagedThreadId;
        int throws = 0;
        void CountThrow(object? _, FirstChanceExceptionEventArgs __)
        {
            if (Environment.CurrentManagedThreadId == thread)
            {
                throws++;
            }
        }

        PlutusData result;
        int consumed;
        AppDomain.CurrentDomain.FirstChanceException += CountThrow;
        try
        {
            result = PlutusData.Read(raw, out consumed);
            if (result is PlutusList list)
            {
                foreach (PlutusData item in list.Value)
                {
                    _ = item;
                }
            }
            if (result is PlutusConstr constr)
            {
                foreach (PlutusData item in constr.Fields)
                {
                    _ = item;
                }
            }
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= CountThrow;
        }
        Assert.NotNull(result.Value);
        Assert.Equal(raw.Length, consumed);
        Assert.Equal(0, throws);
    }

    [Fact]
    public void GenericMapFreshWriterKeepsDuplicatePairs()
    {
        byte[] raw = Convert.FromHexString("A201020103");
        CborMap map = CborMap.Read(raw);
        Assert.Equal(2, map.Value.Count);
        Assert.Equal(raw, CborSerializer.Serialize(CborMap.Create(map.Value)));
    }

    [Fact]
    public void PlutusMapFreshWriterKeepsDuplicatePairs()
    {
        JsonElement golden = ReadPallasGolden("datum");
        byte[] raw = Convert.FromHexString(golden.GetProperty("cborHex").GetString()!);
        AssertPallasInput(golden, raw);
        PlutusMap map = PlutusMap.Read(raw);
        Assert.Equal(PallasPairs(golden), map.Value.Select(pair =>
            (Convert.ToHexStringLower(pair.Key.Raw.Span), Convert.ToHexStringLower(pair.Value.Raw.Span))));
        Assert.Equal(raw, CborSerializer.Serialize(PlutusMap.Create(map.Value)));
    }

    [Fact]
    public void MetadataMapFreshWriterKeepsDuplicatePairs()
    {
        byte[] raw = Convert.FromHexString("A2616101616102");
        MetadatumMap map = MetadatumMap.Read(raw);
        Assert.Equal(2, map.Value.Count);
        Assert.Equal(raw, CborSerializer.Serialize(MetadatumMap.Create(map.Value)));
    }

    [Fact]
    public void KeyedRecordCallerGetsTypedErrorAtRepeatedField()
    {
        byte[] tx = ReadGolden("duplicate-fee");
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => CborSerializer.Deserialize<BabbageTransactionBody>(tx.AsMemory(1)));
        Assert.Equal(76, error.Offset);
        Assert.Equal("2", error.Actual);
    }

    [Fact]
    public void EagerKeyedRecordRejectsAnEquivalentKeyEncoding()
    {
        byte[] data = Convert.FromHexString("A20101180102");
        CborDecodeException direct = Assert.Throws<CborDecodeException>(() => KeyedEager.Read(data));
        Assert.Equal(3, direct.Offset);
        Assert.Equal("1", direct.Actual);
        _ = Assert.Throws<CborDecodeException>(() => CborSerializer.Deserialize<KeyedEager>(data));
    }

    [Theory]
    [InlineData("duplicate-mint-babbage-fallback")]
    [InlineData("duplicate-mint-conway")]
    public void LedgerMintKeepsTheLastPair(string id)
    {
        byte[] tx = ReadGolden(id);
        MultiAssetMint? mint = id == "duplicate-mint-conway"
            ? ConwayTransactionBody.Read(tx.AsMemory(1)).Mint
            : BabbageTransactionBody.Read(tx.AsMemory(1)).Mint;
        Assert.True(mint.HasValue);
        Assert.Equal(2L, Assert.Single(Assert.Single(mint.GetValueOrDefault().Value).Value.Value).Value);
        Assert.Equal(id == "duplicate-mint-conway" ? 1 : 0, CliGolden(id).GetProperty("exitCode").GetInt32());
    }

    [Fact]
    public void NestedLedgerKeyEqualityUsesDecodedValue()
    {
        byte[] data = Convert.FromHexString("A282000082018201008200008202820200");
        RedeemerMap redeemers = RedeemerMap.Read(data);
        Assert.Equal(2UL, Assert.Single(redeemers.Value).Value.ExUnits.Mem);
    }

    [Fact]
    public void ConwayReadsTheSameWithAndWithoutItsEra()
    {
        byte[] data = ReadGolden("ledger-conway");
        PostMaryTransaction tx = Assert.IsType<PostMaryTransaction>(Transaction.Read(data, Era.Conway).Value);
        ConwayCliProjection.Check(tx, data, CliGolden("ledger-conway").GetProperty("stdout"));
        PostMaryTransaction inferred = Assert.IsType<PostMaryTransaction>(CborSerializer.Deserialize<Transaction>(data).Value);
        ConwayCliProjection.Check(inferred, data, CliGolden("ledger-conway").GetProperty("stdout"));
    }

    [Fact]
    public void ConwayPreprodReadsWithTheExplicitEra()
    {
        byte[] raw = ReadGolden("g1-conway");
        PostMaryTransaction tx = Assert.IsType<PostMaryTransaction>(Transaction.Read(raw, Era.Conway, out int consumed).Value);
        Assert.Equal(raw.Length, consumed);
        ConwayCliProjection.Check(tx, raw, CliGolden("g1-conway").GetProperty("stdout"));
        Assert.Equal(raw, CborSerializer.Serialize(tx));
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => Transaction.Read(ReadGolden("ledger-conway"), Era.Alonzo));
        Assert.Equal((84, "18", "field key valid for Alonzo"), (error.Offset, error.Actual, error.Expected));
    }

    [Fact]
    public void PreConwayListRetainsBothEqualSetElements()
    {
        string input = "825820" + new string('0', 64) + "00";
        byte[] raw = Convert.FromHexString("A30082" + input + input + "01800201");
        BabbageTransactionBody body = BabbageTransactionBody.Read(raw);
        TransactionInput[] restored = [.. body.Inputs];
        Assert.Equal(2, restored.Length);
        Assert.Equal(restored[0].Raw.ToArray(), restored[1].Raw.ToArray());
        Assert.Equal(raw, CborSerializer.Serialize(body));
    }

    [Theory]
    [InlineData("00", true)]
    [InlineData("1A80000000", true)]
    [InlineData("1B7FFFFFFFFFFFFFFF", true)]
    [InlineData("1BFFFFFFFFFFFFFFFF", true)]
    [InlineData("20", false)]
    public void MetadataIntegersRetainTheirBaseCase(string hex, bool nonNegative)
    {
        byte[] data = Convert.FromHexString(hex);
        Type expected = nonNegative ? typeof(MetadatumIntUlong) : typeof(MetadatumIntLong);
        Assert.IsType(expected, TransactionMetadatum.Read(data).Value);
    }

    [Theory]
    [InlineData("A206000601", 3)]
    [InlineData("BF06000601FF", 3)]
    public void LazyRecordRejectsRepeatedUnknownKey(string hex, int offset)
    {
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => ConwayTransactionBody.Read(Convert.FromHexString(hex)));
        Assert.Equal((offset, "6", "unique field key"), (error.Offset, error.Actual, error.Expected));
    }

    [Fact]
    public void RewardAccountEquality() => Assert.Equal(2UL, Assert.Single(Withdrawals.Read(Convert.FromHexString("A241AA0141AA02")).Value).Value);
    [Fact]
    public void CredentialEquality() => Assert.Equal(2L, Assert.Single(StakeCredentials.Read(Convert.FromHexString($"A28200581C{Id28}018200581C{Id28}02")).Value).Value);
    [Fact]
    public void VoterEquality() => _ = Assert.Single(Assert.Single(VotingProcedures.Read(Convert.FromHexString($"A28200581C{Id28}A08200581C{Id28}A1825820{Id32B}008201F6")).Value).Value.Value);
    [Fact]
    public void GovActionIdEquality() => Assert.Equal(2, Assert.Single(GovActionIdVotingProcedure.Read(Convert.FromHexString($"A2825820{Id32}008201F6825820{Id32}008202F6")).Value).Value.Vote);

    [Theory]
    [InlineData("84A200800080A0F5F6", 4)]
    [InlineData("84A3008001800200A200800080F5F6", 11)]
    public void ExplicitEraRejectsDuplicatesBeforeReturning(string hex, int offset)
    {
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => Transaction.Read(Convert.FromHexString(hex), Era.Babbage));
        Assert.Equal((offset, "0", "unique field key"), (error.Offset, error.Actual, error.Expected));
    }

    [Fact]
    public void ExplicitEraChecksEnvelopeArity() => Assert.Equal("transaction envelope of 4 fields",
        Assert.Throws<CborDecodeException>(() => Transaction.Read(Convert.FromHexString("83A0A0F6"), Era.Alonzo)).Expected);

    [Fact]
    public void ExplicitOlderEraBindsBodyAndWitnesses()
    {
        byte[] raw = Convert.FromHexString("84A3008001800201A0F5F6");
        PostMaryTransaction tx = Assert.IsType<PostMaryTransaction>(Transaction.Read(raw, Era.Alonzo).Value);
        _ = Assert.IsType<AlonzoTransactionBody>(tx.Body.Value);
        _ = Assert.IsType<AlonzoTransactionWitnessSet>(tx.Witnesses.Value);
        _ = Assert.IsType<ConwayTransactionBody>(PostMaryTransaction.Read(raw).Body.Value);
    }

    [Fact]
    public void EraLessBodyKeySixChoosesAnOlderBody() =>
        _ = Assert.IsType<AlonzoTransactionBody>(PostMaryTransaction.Read(Convert.FromHexString("84A40080018002000682A000A0F5F6")).Body.Value);

    [Fact]
    public void EraLessBodyRefusesAMissingBreak()
    {
        byte[] raw = Convert.FromHexString("BF008001800200");
        _ = Assert.Throws<CborDecodeException>(() => TransactionBody.Read(raw));
        _ = Assert.Throws<CborDecodeException>(() => CborSerializer.Deserialize<TransactionBody>(raw));
    }

    [Fact]
    public void EraLessBodyRefusesABreakAsAValue()
    {
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => TransactionBody.Read(Convert.FromHexString("A30080018002FF")));
        Assert.Equal((6, "map value"), (error.Offset, error.Expected));
    }

    [Theory]
    [InlineData("A10C00")]
    [InlineData("A10D00")]
    [InlineData("A10E820900")]
    [InlineData("A10F00")]
    public void ProtocolUpdateReadsOldKey(string hex) =>
        Assert.True(ProtocolParamUpdate.Read(Convert.FromHexString(hex)) is BabbageProtocolParamUpdate);

    [Fact]
    public void ProtocolUpdateRefusesMixedKeys() => Assert.Equal("one era's update fields",
        Assert.Throws<CborDecodeException>(() => ProtocolParamUpdate.Read(Convert.FromHexString("A20E820800181901"))).Expected);

    [Fact]
    public void FreshPairListsKeepIndefiniteFraming()
    {
        byte[] raw = Convert.FromHexString("BF01020103FF");
        Assert.Equal(raw, CborMap.Create(CborMap.Read(raw).Value).Raw.ToArray());
        Assert.Equal(raw, MetadatumMap.Create(MetadatumMap.Read(raw).Value).Raw.ToArray());
        Assert.Equal(raw, PlutusMap.Create(PlutusMap.Read(raw).Value).Raw.ToArray());
    }

    [Fact]
    public void RuntimeAmbiguityNamesCasesAndContextualReaders()
    {
        CborDecodeException overlap = Assert.Throws<CborDecodeException>(() => IOverlap.Read(Convert.FromHexString("8101")));
        Assert.Contains("OverlapRequired, OverlapOptional", overlap.Expected, StringComparison.Ordinal);
        _ = Assert.IsType<OverlapOptional>(IOverlap.Read(Convert.FromHexString("81F6")));
        Assert.Contains("MultiAssetMint.Read", Assert.Throws<CborDecodeException>(() => MultiAsset.Read(Convert.FromHexString("A0"))).Expected, StringComparison.Ordinal);
        Assert.Contains("BlockWithEra.Read", Assert.Throws<CborDecodeException>(() => Block.Read(BlockFixture("shelley1.block").Block.Raw)).Expected, StringComparison.Ordinal);
        Assert.Contains("MapUnionA, MapUnionB", Assert.Throws<CborDecodeException>(() => IMapUnion.Read(Convert.FromHexString("A10101"))).Expected, StringComparison.Ordinal);
    }

    [Fact]
    public void ByronMainBlockIsNotRejectedByTheOpaqueProofShape() => _ = Assert.IsType<ByronMainBlock>(Block.Read(BlockFixture("byron1.block").Block.Raw).Value);
    [Fact]
    public void TaggedOrLargeGenericPrimitive() { Assert.Equal(2_147_483_648L, Assert.IsType<CborLong>(CborPrimitive.Read(Convert.FromHexString("1A80000000")).Value).Value); _ = Assert.Throws<CborDecodeException>(() => CborPrimitive.Read(Convert.FromHexString("C18101"))); }
    [Fact]
    public void PlutusRejectsAnUnrelatedSemanticTag() => _ = Assert.Throws<CborDecodeException>(() => PlutusData.Read(Convert.FromHexString("D9010280")));

    [Fact]
    public void MalformedTupleScanStaysTypedForDirectCallers()
    {
        CborDecodeException tuple = Assert.Throws<CborDecodeException>(() => IDepthOne.Read(Convert.FromHexString("82016261")));
        Assert.Contains("DepthOneB.Value", tuple.TypePath, StringComparison.Ordinal);
        Assert.Equal(3, tuple.Offset);
        _ = Assert.IsType<SAIB.Cbor.CborException>(tuple.InnerException);
    }

    [Fact]
    public void MalformedConstructorScanStaysTypedForDirectCallers() =>
        _ = Assert.Throws<CborDecodeException>(() => PlutusConstr.Read(Convert.FromHexString("D866")));

    [Fact]
    public void ConstructorArityErrorPointsAtArray() =>
        Assert.Equal(3, Assert.Throws<CborDecodeException>(() => PlutusConstr.Read(Convert.FromHexString("D9006680"))).Offset);

    [Fact]
    public void OptionalTrailingFieldDoesNotBypassAmbiguity()
    {
        byte[] shared = [0x81, 1];
        Assert.Equal(1, RangeShort.Read(shared).Value);
        Assert.Equal(1, RangeLong.Read(shared).Value);
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => IRange.Read(shared));
        Assert.Contains("RangeShort", error.Expected, StringComparison.Ordinal);
        Assert.Contains("RangeLong", error.Expected, StringComparison.Ordinal);
        Assert.Equal(2, Assert.IsType<RangeLong>(IRange.Read((byte[])[0x82, 1, 2])).Tail);
        CborDecodeException badBreak = Assert.Throws<CborDecodeException>(() => IRange.Read((byte[])[0x82, 1, 0xFF]));
        Assert.Equal((2, "Chrysalis.Codec.Test.IRange.Chrysalis.Codec.Test.RangeLong.Tail", "integer"), (badBreak.Offset, badBreak.TypePath, badBreak.Expected));
    }

    [Fact]
    public void WalkAcceptsFormConstrainedAndChunkedWires()
    {
        WalkIndefinite one = Assert.IsType<WalkIndefinite>(IWalk.Read(Convert.FromHexString("82019F01FF"), out int consumed));
        Assert.Equal((1, 5, null), (one.Head, consumed, one.Tail));
        Assert.Equal([1], one.Xs);
        Assert.Empty(Assert.IsType<WalkIndefinite>(IWalk.Read(Convert.FromHexString("82019FFF"), out consumed)).Xs);
        Assert.Equal(4, consumed);
        Assert.Equal([1], Assert.IsType<WalkIndefinite>(IWalk.Read(Convert.FromHexString("8201C69F01FF"), out consumed)).Xs);
        Assert.Equal(6, consumed);
        byte[] wideWire = Convert.FromHexString("85BF0102FF8103A104055F410A410BFF7FFF");
        WalkWide wide = Assert.IsType<WalkWide>(IWalk.Read(wideWire, out consumed));
        Assert.Equal((wideWire.Length, 2, 5, ""), (consumed, Assert.Single(wide.IndefMap).Value, Assert.Single(wide.DefMap).Value, wide.Text));
        Assert.Equal([3], wide.DefList);
        Assert.Equal([0x0A, 0x0B], wide.Bytes.ToArray());
        Assert.Null(Assert.IsType<WalkWide>(IWalk.Read(Convert.FromHexString("86BFFF80A04060F6"), out _)).OptDefList);
        Assert.Equal([7], Assert.IsType<WalkWide>(IWalk.Read(Convert.FromHexString("86BFFF80A040608107"), out _)).OptDefList);
    }

    [Theory]
    [InlineData("9F019F01FFFF", false, true)]
    [InlineData("9FBFFF80A04060FF", true, true)]
    [InlineData("82019F01", false, false)]
    [InlineData("9FBFFF80A10405407FFF810705", true, false)]
    public void DirectReadersHonorIndefiniteEnds(string hex, bool wide, bool accepted)
    {
        byte[] data = Convert.FromHexString(hex);
        ICborType Read() => wide ? WalkWide.Read(data) : WalkIndefinite.Read(data);
        if (accepted)
        {
            Assert.Null(wide ? Assert.IsType<WalkWide>(Read()).Tail : Assert.IsType<WalkIndefinite>(Read()).Tail);
            return;
        }
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => _ = Read());
        Assert.Equal((data.Length, "end of indefinite array"), (error.Offset, error.Expected));
        Assert.EndsWith(wide ? "WalkWide" : "WalkIndefinite.Xs", error.TypePath, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("820180", 2, "WalkIndefinite.Xs", "indefinite array", false)]
    [InlineData("8201819FFF", 2, "WalkIndefinite.Xs", "indefinite array", false)]
    [InlineData("8201C680", 2, "WalkIndefinite.Xs", "indefinite array", false)]
    [InlineData("82019F01", 4, "WalkIndefinite.Xs", "indefinite array", true)]
    [InlineData("820198", 3, "WalkIndefinite.Xs", "indefinite array", true)]
    [InlineData("820102", 2, "WalkIndefinite.Xs", "indefinite array", false)]
    [InlineData("8201F6", 2, "WalkIndefinite.Xs", "indefinite array", false)]
    [InlineData("85A080A04060", 1, "WalkWide.IndefMap", "indefinite map", false)]
    [InlineData("85BFFF9FFFA04060", 3, "WalkWide.DefList", "definite array", false)]
    [InlineData("85BFFF80BFFF4060", 4, "WalkWide.DefMap", "definite map", false)]
    [InlineData("85BFFF80A05F6161FF60", -1, "WalkWide.Bytes", "byte string", true)]
    [InlineData("85BFFF80A05F4101", -1, "WalkWide.Bytes", "byte string", true)]
    [InlineData("85BFFF80A0407F4161FF", -1, "WalkWide.Text", "text string", true)]
    [InlineData("85BFFF80A0407F6161", -1, "WalkWide.Text", "text string", true)]
    [InlineData("86BFFF80A0407F61616162FF9FFF", 12, "WalkWide.OptDefList", "definite array", false)]
    public void WalkRefusesWrongFormAndMalformedWires(string hex, int offset, string field, string expected, bool saibCause)
    {
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => IWalk.Read(Convert.FromHexString(hex)));
        Assert.Equal($"Chrysalis.Codec.Test.IWalk.Chrysalis.Codec.Test.{field}", error.TypePath);
        Assert.Equal(expected, error.Expected);
        if (offset >= 0)
        {
            Assert.Equal(offset, error.Offset);
        }
        Assert.Equal(saibCause, error.InnerException is SAIB.Cbor.CborException);
        Assert.Equal(saibCause, error.InnerException is not null);
    }

    [Theory]
    [InlineData(true, "83010103")]
    [InlineData(false, "821BFFFFFFFFFFFFFFFF6161")]
    public void UnionDecodeFailureKeepsOneUnionPrefixAndDirectCause(bool bySize, string hex)
    {
        byte[] data = Convert.FromHexString(hex);
        CborDecodeException direct = bySize ? Assert.Throws<CborDecodeException>(() => WalkIndefinite.Read(data)) : Assert.Throws<CborDecodeException>(() => DepthOneB.Read(data));
        CborDecodeException union = bySize ? Assert.Throws<CborDecodeException>(() => IWalk.Read(data)) : Assert.Throws<CborDecodeException>(() => IDepthOne.Read(data));
        string prefix = (bySize ? typeof(IWalk) : typeof(IDepthOne)).FullName!;
        Assert.Equal($"{prefix}.{direct.TypePath}", union.TypePath);
        Assert.Equal((direct.Offset, direct.Expected, direct.Actual), (union.Offset, union.Expected, union.Actual));
        Assert.Equal(direct.TypePath, Assert.IsType<CborDecodeException>(union.InnerException).TypePath);
    }

    private static BlockWithEra BlockFixture(string name) => BlockWithEra.Read(Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", name)).Trim()));

    internal static JsonElement ReadPallasGolden(string id)
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "PallasGoldens.json")));
        return manifest.RootElement.GetProperty(id).Clone();
    }

    internal static void AssertPallasInput(JsonElement row, ReadOnlySpan<byte> data) =>
        Assert.Equal(row.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(data)));

    internal static IEnumerable<(string Key, string Value)> PallasPairs(JsonElement row) =>
        row.GetProperty("pairs").EnumerateArray().Select(pair => (pair[0].GetString()!, pair[1].GetString()!));

    private static JsonElement CliGolden(string id)
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "CliGoldens.json")));
        return manifest.RootElement.GetProperty("rows").EnumerateArray().Single(x => x.GetProperty("id").GetString() == id).Clone();
    }

    // The ledger reads a tag-30 rational in either array form (Cardano.Ledger.Binary.Plain decodeRationalWithTag:
    // decodeCollectionWithLen decodeListLenOrIndef), as a pool margin or a voting threshold; what was read keeps its bytes.
    [Fact]
    public void ARationalInTheIndefiniteFormIsRead()
    {
        byte[] wire = Convert.FromHexString("D81E9F0102FF");
        CborRationalNumber half = CborSerializer.Deserialize<CborRationalNumber>(wire);
        Assert.Equal((1UL, 2UL), (half.Numerator, half.Denominator));
        Assert.Equal(wire, CborSerializer.Serialize(half));
    }

    private static byte[] ReadGolden(string id)
    {
        JsonElement row = CliGolden(id);
        byte[] data = Convert.FromHexString(row.GetProperty("cborHex").GetString()!);
        Assert.Equal(row.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(data)));
        return data;
    }
}

[CborSerializable, CborMap]
public partial record KeyedEager([CborProperty(1)] int Value) : CborRecord;

[CborSerializable, CborUnion] public partial interface IOverlap : ICborType;
[CborSerializable, CborList] public readonly partial record struct OverlapRequired : IOverlap { [CborOrder(0)] public partial int Value { get; } }
[CborSerializable, CborList] public readonly partial record struct OverlapOptional : IOverlap { [CborOrder(0)] public partial int? Value { get; } }
// Two map cases no reading can tell apart: a row reads it to see Read refuse the input and name both cases.
#pragma warning disable CHCB001
[CborSerializable, CborUnion] public partial interface IMapUnion : ICborType;
#pragma warning restore CHCB001
[CborSerializable, CborMap] public readonly partial record struct MapUnionA : IMapUnion { [CborProperty(1)] public partial int Value { get; } }
[CborSerializable, CborMap] public readonly partial record struct MapUnionB : IMapUnion { [CborProperty(2)] public partial int Value { get; } }

[CborSerializable, CborUnion] public partial interface IRange : ICborType;
[CborSerializable, CborList] public readonly partial record struct RangeShort : IRange { [CborOrder(0)] public partial int Value { get; } }
[CborSerializable, CborList] public readonly partial record struct RangeLong : IRange { [CborOrder(0)] public partial int Value { get; } [CborOrder(1)] public partial int? Tail { get; } }

[CborSerializable, CborUnion] public partial interface IWalk : ICborType;
[CborSerializable, CborList] public partial record WalkIndefinite([CborOrder(0)] int Head, [CborOrder(1), CborIndefinite] List<int> Xs, [CborOrder(2)] int? Tail) : CborRecord, IWalk;
[CborSerializable, CborList]
public partial record WalkWide(
    [CborOrder(0), CborIndefinite] Dictionary<int, int> IndefMap, [CborOrder(1), CborDefinite] List<int> DefList,
    [CborOrder(2), CborDefinite] Dictionary<int, int> DefMap, [CborOrder(3)] ReadOnlyMemory<byte> Bytes,
    [CborOrder(4)] string Text, [CborOrder(5), CborDefinite] List<int>? OptDefList, [CborOrder(6)] int? Tail) : CborRecord, IWalk;
