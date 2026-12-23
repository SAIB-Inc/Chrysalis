using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;

namespace Chrysalis.Codec.Test;

// D17 provenance (Apache-2.0): ouroboros-consensus release-ouroboros-consensus-5.4.0.0 (808e4005),
// ouroboros-consensus-cardano/golden/cardano/QueryVersion3/CardanoNodeToClientVersion19/
// Result_Dijkstra_EmptyPParams, Result_Conway_EmptyPParams and Result_Babbage_EmptyPParams, read through ProtocolParams.
public sealed class DijkstraParameterTests
{
    private const string OcSha = "08b842dc127d5a475e31667365024e9d39e6524c9cb0e3ffddf7be553ce17810";
    private const string OcGolden = "819836000000190800000000001864d81e820001d81e820001d81e820001820c000000a082d81e820001d81e8200018200008200000018960585d81e820001d81e820001d81e820001d81e820001d81e8200018ad81e820001d81e820001d81e820001d81e820001d81e820001d81e820001d81e820001d81e820001d81e820001d81e820001000000000000d81e820001000001d81e82011b8ac7230489e80000f6d81e82000100000000d81e82000100008200000000d81e82011b8ac7230489e80000000080d81e8200010000";
    private const string ConwayGolden = "81981f000000190800000000001864d81e820001d81e820001d81e8200018209000000a082d81e820001d81e8200018200008200000018960585d81e820001d81e820001d81e820001d81e820001d81e8200018ad81e820001d81e820001d81e820001d81e820001d81e820001d81e820001d81e820001d81e820001d81e820001d81e820001000000000000d81e820001";
    private const string BabbageGolden = "8196000000190800000000001864d81e820001d81e820001d81e8200018207000000a082d81e820001d81e82000182000082000000189605";

    // SYNTHETIC: hand-assembled, not ledger-encoded. Schema: cardano-ledger 95b369053fd32422695a81fb7d5289d6dd35eee2,
    // eras/dijkstra/impl/cddl/data/dijkstra.cddl:713-735 (protocol_param_update, keys 34 to 56).
    // A and B: the value, or the numerator and the denominator, or the memory and the steps (key 47). In an answer, key 53 is a one-item list.
    private static readonly (int Key, string ItemHex, ulong A, ulong B)[] SyntheticUpdateRows =
    [
        (34, "1903e9", 1001, 0),
        (35, "1903ea", 1002, 0),
        (36, "1903eb", 1003, 0),
        (37, "d81e820605", 6, 5),
        (38, "d81e820702", 7, 2),
        (39, "d81e820318c8", 3, 200),
        (40, "1903ec", 1004, 0),
        (41, "1903ed", 1005, 0),
        (42, "1903ee", 1006, 0),
        (43, "1903ef", 1007, 0),
        (44, "d81e820304", 3, 4),
        (45, "1903f0", 1008, 0),
        (46, "1903f1", 1009, 0),
        (47, "821903f21903f3", 1010, 1011),
        (48, "1903f4", 1012, 0),
        (49, "1903f5", 1013, 0),
        (50, "d81e820102", 1, 2),
        (51, "1903f6", 1014, 0),
        (52, "1903f7", 1015, 0),
        (53, "1903f8", 1016, 0),
        (54, "d81e820114", 1, 20),
        (55, "1903f9", 1017, 0),
        (56, "1903fa", 1018, 0)
    ];

    [Fact]
    public void ASyntheticUpdateWithEveryNewKeyReadsThroughTheUnion()
    {
        byte[] bytes = Checked(SyntheticUpdate(), "edd3b62fad3dd9e9bb8a31043114b5c218d32d5c215eb31dbe90f40eb16aa3c5");
        DijkstraProtocolParamUpdate update = Assert.IsType<DijkstraProtocolParamUpdate>(ProtocolParamUpdate.Read(bytes).Value);
        AssertRows(update);
        Assert.False(update.ClearsMaxPledgeLeverage);
        Assert.False(update.ClearsPerasBootstrapRound);
        Assert.Equal(bytes, update.Raw.ToArray());
    }

    // SYNTHETIC: hand-assembled maps with no entry, one entry or two entries, every key a small integer (0, 12, 25, 34, 56 or 57) and every value the integer 1.
    [Theory]
    [InlineData("A0", nameof(ConwayProtocolParamUpdate))]
    [InlineData("A10001", nameof(ConwayProtocolParamUpdate))]
    [InlineData("A1181901", nameof(ConwayProtocolParamUpdate))]
    [InlineData("A10C01", nameof(BabbageProtocolParamUpdate))]
    [InlineData("A2181901182201", nameof(DijkstraProtocolParamUpdate))]
    [InlineData("A1183801", nameof(DijkstraProtocolParamUpdate))]
    [InlineData("A1183901", nameof(ConwayProtocolParamUpdate))]
    [InlineData("A20C01182201", null)]
    [InlineData("A20C01181901", null)]
    public void UpdateKeysSelectTheCase(string hex, string? caseName)
    {
        byte[] bytes = Convert.FromHexString(hex);
        if (caseName is null)
        {
            _ = Assert.Throws<CborDecodeException>(() => ProtocolParamUpdate.Read(bytes));
            return;
        }
        Assert.Equal(caseName, ProtocolParamUpdate.Read(bytes).Value?.GetType().Name);
    }

    // SYNTHETIC: hand-assembled one-entry maps holding key 34 with the integer 1, key 38 or 53 with nil, key 38 with F7 or with the rational 7/2, or key 53 with the integer 1016.
    [Theory]
    [InlineData(38, "A1182201", null, false)]
    [InlineData(38, "A11826F6", null, true)]
    // F7 is not valid ledger CBOR for these keys (the schema allows nil only); it is read as nil, like the generated getter.
    [InlineData(38, "A11826F7", null, true)]
    [InlineData(38, "A11826D81E820702", "7/2", false)]
    [InlineData(53, "A1182201", null, false)]
    [InlineData(53, "A11835F6", null, true)]
    [InlineData(53, "A118351903F8", "1016", false)]
    public void OptionalUpdateKeysTellAbsentNilAndSet(int key, string hex, string? value, bool clears)
    {
        DijkstraProtocolParamUpdate update = DijkstraProtocolParamUpdate.Read(Convert.FromHexString(hex));
        Assert.Equal(value, Show(key == 38 ? update.MaxPledgeLeverage : update.PerasBootstrapRound));
        Assert.Equal(clears, key == 38 ? update.ClearsMaxPledgeLeverage : update.ClearsPerasBootstrapRound);
    }

    // SYNTHETIC: hand-assembled one-entry maps holding a malformed value, key 38 with the integer 1 or with a rational tag over three items, key 53 with a text string.
    [Theory]
    [InlineData(38, "A1182601")]
    [InlineData(38, "A11826D81E83070201")]
    [InlineData(53, "A118356178")]
    public void AMalformedOptionalValueIsRefusedWhenRead(int key, string hex)
    {
        DijkstraProtocolParamUpdate update = DijkstraProtocolParamUpdate.Read(Convert.FromHexString(hex));
        _ = Assert.Throws<CborDecodeException>(() => key == 38 ? update.MaxPledgeLeverage : update.PerasBootstrapRound);
    }

    // SYNTHETIC: a one-entry map whose key is a text string, and one whose key 38 ends the buffer before its value.
    [Theory]
    [InlineData("A1616AF6")]
    [InlineData("A11826")]
    public void ANilScanRefusesAKeyThatIsNoIntegerAndABufferThatEndsAfterAKey(string hex)
    {
        MethodInfo isNil = typeof(ProtocolParamUpdate).Assembly.GetType("Chrysalis.Codec.Types.Cardano.Core.Protocol.ProtocolUpdateWire", throwOnError: true)!.GetMethod("IsNil", BindingFlags.NonPublic | BindingFlags.Static)!;
        TargetInvocationException refused = Assert.Throws<TargetInvocationException>(() => isNil.Invoke(null, [new ReadOnlyMemory<byte>(Convert.FromHexString(hex)), 38]));
        _ = Assert.IsType<CborDecodeException>(refused.InnerException);
    }

    // SYNTHETIC: a cost model map whose key 3 holds (index * 37) - 5000 for each index, definite or indefinite; keys 0 to 2 are short lists.
    [Theory]
    [InlineData(251, false)]
    [InlineData(251, true)]
    [InlineData(369, false)]
    [InlineData(369, true)]
    public void PlutusV4CostModelReadsAtAnyLength(int length, bool indefinite)
    {
        long[] fourth = [.. Enumerable.Range(0, length).Select(static index => (index * 37L) - 5000)];
        CostMdls models = CostMdls.Read((byte[])[0xA4, 0x00, 0x83, 1, 2, 3, 0x01, 0x9F, 0x23, 0xFF, 0x02, 0x82, 5, 6, 0x03, .. IntList(fourth, indefinite)]);
        Assert.Equal((long[])[1, 2, 3, -4, 5, 6], (long[])[.. models.PlutusV1!.Value, .. models.PlutusV2!.Value, .. models.PlutusV3!.Value]);
        Assert.Equal(fourth, models.PlutusV4!.Value.ToArray());
        Assert.Equal(indefinite, models.PlutusV4!.Value.IsIndefinite);
    }

    // SYNTHETIC: [0: [1]], a cost model map without key 3.
    [Fact]
    public void ACostModelMapWithoutKeyThreeHasNoV4() => Assert.Null(CostMdls.Read(Convert.FromHexString("A1008101")).PlutusV4);

    [Fact]
    public void TheDijkstraAnswerHasFiftyFourFields()
    {
        byte[] golden = Checked(Convert.FromHexString(OcGolden), OcSha);
        ProtocolParams parameters = ProtocolParams.Read(golden.AsMemory(1), out int consumed);
        Assert.Equal(205, consumed);
        Assert.Equal(golden[1..], parameters.Raw.ToArray());
        Assert.Null(parameters.MaxPledgeLeverage);
        Assert.True(parameters.PerasBootstrapRound is { Count: 0 });
        Assert.Equal(12UL, parameters.ProtocolVersion?.Major);
        Assert.Equal(0UL, parameters.ProtocolVersion?.SequenceNumber);
    }

    // SYNTHETIC: this row proves that each new member is read at the place the code gives it, one place per member after the 31 old ones, in the order of the [CborOrder] values.
    // That order, the rational of a set key 38 and the one-item list of a set key 53 in an answer are ASSUMED, not taken from a cited source: the golden holds only nil at place 36 and an empty list at place 51, and the schema above is the update map's.
    [Fact]
    public void ASyntheticAnswerReadsEveryNewMemberAtTheCodesPlace()
    {
        byte[] answer = Checked(SyntheticAnswer(), "e78649060b1b31d0590c2df4ef70219f61f9d72a1a6208b0cacf8e1de9861e11");
        ProtocolParams parameters = ProtocolParams.Read(answer.AsMemory(1), out int consumed);
        Assert.Equal(answer.Length - 1, consumed);
        AssertRows(parameters);
    }

    // A copy of the Dijkstra golden with its Raw cleared is written afresh: 54 items, nil at place 36, as the node wrote it.
    [Fact]
    public void AFreshDijkstraAnswerWritesNilInPlace()
    {
        byte[] answer = Checked(Convert.FromHexString(OcGolden), OcSha)[1..];
        byte[] written = CborSerializer.Serialize(ProtocolParams.Read(answer) with { Raw = default });
        Assert.Equal(answer, written);
        ProtocolParams again = ProtocolParams.Read(written);
        Assert.Null(again.MaxPledgeLeverage);
        Assert.Equal((0UL, 1UL), Pair(again.MinPoolMargin));
    }

    // Create with only the last member set writes nil at the 53 places before it, so that the member reads back at its own place.
    [Fact]
    public void CreateKeepsPlacesBeforeALateMember()
    {
        ProtocolParams created = ProtocolParams.Create(refInputsCostPerDatumByte: 1018UL);
        Assert.Equal(1018UL, created.RefInputsCostPerDatumByte);
        Assert.Null(created.MinFeeA);
        Assert.Null(created.MaxPledgeLeverage);
    }

    [Theory]
    [InlineData(ConwayGolden, "b52dc0f91266ed17b294be5ab42654f58a433c3b25dbd7d8e4125f364fe46f72", 9UL)]
    [InlineData(BabbageGolden, "dd1fb4c34cb5358cd8e51877d34e48f68026d21bbbc738911d0c9f03681f26fe", 7UL)]
    public void OlderAnswersStillRead(string hex, string sha256, ulong major)
    {
        byte[] answer = Checked(Convert.FromHexString(hex), sha256);
        ProtocolParams parameters = ProtocolParams.Read(answer.AsMemory(1), out int consumed);
        Assert.Equal(answer.Length - 1, consumed);
        Assert.Equal(major, parameters.ProtocolVersion?.Major);
        Assert.All(Values(parameters), static value => Assert.Null(value));
        Assert.Equal(answer[1..], CborSerializer.Serialize(parameters with { Raw = default }));
    }

    [Fact]
    public void AListOfFiftyFiveIsRefused()
    {
        byte[] golden = Checked(Convert.FromHexString(OcGolden), OcSha);
        byte[] tooLong = [0x98, 0x37, .. golden[3..], 0x00];
        _ = Assert.Throws<CborDecodeException>(() => ProtocolParams.Read(tooLong));
    }

    private static readonly string[] NewNames =
    [
        "MaxRefScriptSizePerBlock", "MaxRefScriptSizePerTx", "RefScriptCostStride", "RefScriptCostMultiplier", "MaxPledgeLeverage", "MinPoolMargin",
        "LeiosAnnouncementPeriodLength", "LeiosVotePeriodLength", "LeiosDiffusionPeriodLength", "LeiosCommitteeSize", "LeiosQuorumStakeThreshold",
        "MaxEndorserBlockReferencesSize", "MaxEndorserBlockTxsSize", "MaxEndorserBlockExUnits", "MaxRefScriptSizePerEndorserBlock", "PerasMinCandidateBlockAge",
        "PerasHealingFactor", "PerasCertBoost", "PerasTargetCommitteeSize", "PerasBootstrapRound", "PerasQuorumThresholdSafetyMargin",
        "RefInputsCostPerMultiAssetPolicy", "RefInputsCostPerDatumByte"
    ];

    private static byte[] Checked(byte[] bytes, string sha256)
    {
        Assert.Equal(sha256, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        return bytes;
    }

    // The update map: 23 entries, each `18`, the key and the item.
    private static byte[] SyntheticUpdate() => [0xB7, .. SyntheticUpdateRows.SelectMany(static row => (byte[])[0x18, (byte)row.Key, .. Convert.FromHexString(row.ItemHex)])];

    // The answer: the first 145 bytes of the Dijkstra golden (`81`, the list header of 54 and items 1 to 31), then each item; key 53's is wrapped in a list.
    private static byte[] SyntheticAnswer() => [
        .. Checked(Convert.FromHexString(OcGolden), OcSha)[..145],
        .. SyntheticUpdateRows.SelectMany(static row => row.Key == 53 ? [0x81, .. Convert.FromHexString(row.ItemHex)] : Convert.FromHexString(row.ItemHex))];

    private static object?[] Values(object source) => [.. NewNames.Select(name => source.GetType().GetProperty(name)!.GetValue(source))];

    private static void AssertRows(object source)
    {
        object?[] values = Values(source);
        for (int index = 0; index < values.Length; index++)
        {
            Assert.Equal((SyntheticUpdateRows[index].A, SyntheticUpdateRows[index].B), Pair(values[index]));
        }
    }

    private static (ulong, ulong) Pair(object? value) => value switch
    {
        ulong number => (number, 0UL),
        CborRationalNumber ratio => (ratio.Numerator, ratio.Denominator),
        ExUnits units => (units.Mem, units.Steps),
        CborList<ulong> list => (Assert.Single(list), 0UL),
        _ => throw new InvalidOperationException("The value is missing or of another type.")
    };

    private static string? Show(object? value) => value switch
    {
        null => null,
        CborRationalNumber ratio => string.Create(CultureInfo.InvariantCulture, $"{ratio.Numerator}/{ratio.Denominator}"),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)
    };

    private static byte[] Head(byte major, ulong argument) => argument switch
    {
        < 24 => [(byte)(major | argument)],
        < 256 => [(byte)(major | 0x18), (byte)argument],
        _ => [(byte)(major | 0x19), (byte)(argument >> 8), (byte)(argument & 0xFF)]
    };

    private static byte[] IntList(long[] values, bool indefinite) => indefinite
        ? [0x9F, .. values.SelectMany(Int), 0xFF]
        : [.. Head(0x80, (ulong)values.Length), .. values.SelectMany(Int)];

    private static byte[] Int(long value) => value < 0 ? Head(0x20, (ulong)(-1 - value)) : Head(0x00, (ulong)value);
}
