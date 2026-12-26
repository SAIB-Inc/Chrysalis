using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Network.Cbor.BlockFetch;
using TransactionId = Chrysalis.Codec.Types.Plutus.TransactionId;
using VerificationKeyCredential = Chrysalis.Codec.Types.Plutus.Address.VerificationKeyCredential;

namespace Chrysalis.Codec.Test;

// An encoded value takes tag 24 once, or no tag; a byte string or a list inside Plutus data takes no tag (C2 41 AA is an integer, D87A 80 a constructor).
public class ByteStringTagTests
{
    private static void AssertRefused(CborDecodeException refusal, string typePath, int offset, string expected, string actual) =>
        Assert.Equal((typePath, offset, expected, actual), (refusal.TypePath, refusal.Offset, refusal.Expected, refusal.Actual));

    [Fact]
    public void EncodedValueReadsTag24OrNoTagAndRefusesAnotherTag()
    {
        Assert.Equal("AA", Convert.ToHexString(CborEncodedValue.Read(Convert.FromHexString("D81841AA")).Value.Span));
        Assert.Equal("AA", Convert.ToHexString(CborEncodedValue.Read(Convert.FromHexString("41AA")).Value.Span));
        AssertRefused(Assert.Throws<CborDecodeException>(() => CborEncodedValue.Read(Convert.FromHexString("C141AA"))),
            "Chrysalis.Codec.Types.CborEncodedValue.Value", 0, "tag 24", "1");
        AssertRefused(Assert.Throws<CborDecodeException>(() => CborEncodedValue.Read(Convert.FromHexString("D9EA60D81841AA"))),
            "Chrysalis.Codec.Types.CborEncodedValue.Value", 0, "tag 24", "60000");
    }

    [Fact]
    public void GeneratedEncodedFieldReadsTag24OnceOrNoTag()
    {
        Assert.Equal("80", Convert.ToHexString(BlockBody.Read(Convert.FromHexString("8204D8184180")).Body.Value.Span));
        Assert.Equal("80", Convert.ToHexString(BlockBody.Read(Convert.FromHexString("82044180")).Body.Value.Span));
        AssertRefused(Assert.Throws<CborDecodeException>(() => BlockBody.Read(Convert.FromHexString("8204C14180"))),
            "Chrysalis.Network.Cbor.BlockFetch.BlockBody.Body", 2, "tag 24", "1");
        AssertRefused(Assert.Throws<CborDecodeException>(() => BlockBody.Read(Convert.FromHexString("8204D818D8184180"))),
            "Chrysalis.Network.Cbor.BlockFetch.BlockBody.Body", 4, "byte string", "semantic tag");
    }

    [Fact]
    public void PlutusByteStringsTakeNoTag()
    {
        Assert.Equal("AA", Convert.ToHexString(PlutusBoundedBytes.Read(Convert.FromHexString("41AA")).Value.Span));
        Assert.Equal("AA", Convert.ToHexString(TransactionId.Read(Convert.FromHexString("D8798141AA")).Hash.Span));
        Assert.Equal("AA", Convert.ToHexString(VerificationKeyCredential.Read(Convert.FromHexString("D8798141AA")).VerificationKeyHash.Span));
        Assert.Equal("AA", Convert.ToHexString(PlutusBytesDatum.Read(Convert.FromHexString("D8798141AA")).Owner));

        const string bounded = "Chrysalis.Codec.Types.Cardano.Core.Common.PlutusBoundedBytes.Value";
        AssertRefused(Assert.Throws<CborDecodeException>(() => PlutusBoundedBytes.Read(Convert.FromHexString("C241AA"))), bounded, 0, "byte string", "semantic tag");
        // The tagged bytes of the TaggedMemory wire form, which the other byte readers still take.
        AssertRefused(Assert.Throws<CborDecodeException>(() => PlutusBoundedBytes.Read(Convert.FromHexString("D9EA605F4182420102FF"))), bounded, 0, "byte string", "semantic tag");
        AssertRefused(Assert.Throws<CborDecodeException>(() => TransactionId.Read(Convert.FromHexString("D87981C241AA"))),
            "Chrysalis.Codec.Types.Plutus.TransactionId.Hash", 3, "byte string", "semantic tag");
        AssertRefused(Assert.Throws<CborDecodeException>(() => VerificationKeyCredential.Read(Convert.FromHexString("D87981C241AA"))),
            "Chrysalis.Codec.Types.Plutus.Address.VerificationKeyCredential.VerificationKeyHash", 3, "byte string", "semantic tag");
        AssertRefused(Assert.Throws<CborDecodeException>(() => PlutusBytesDatum.Read(Convert.FromHexString("D87981C241AA"))),
            "Chrysalis.Codec.Test.PlutusBytesDatum.Owner", 3, "byte string", "semantic tag");
    }

    [Fact]
    public void PlutusConstructorFieldsTakeNoSecondTag()
    {
        // plutus-core's Data decoder reads the field list right after a constructor's tag, or after the alternative of the tag-102 form.
        AssertRefused(Assert.Throws<CborDecodeException>(() => PlutusListValue.Read(Convert.FromHexString("D879D9010281820102"))),
            "Chrysalis.Codec.Test.PlutusListValue", 2, "array", "semantic tag");
        AssertRefused(Assert.Throws<CborDecodeException>(() => PlutusListDatum.Read(Convert.FromHexString("D8668200D9010282820102820304"))),
            "Chrysalis.Codec.Test.PlutusListDatum", 4, "array", "semantic tag");
    }

    [Fact]
    public void PlutusListsTakeNoTag()
    {
        PlutusListDatum datum = PlutusListDatum.Read(Convert.FromHexString("D87982820102820304"));
        Assert.Equal([1L, 2L], datum.Prices);
        Assert.Equal((3L, 4L), (datum.Pair.A, datum.Pair.B));
        Assert.Equal([1L, 2L], PlutusListValue.Read(Convert.FromHexString("D87981820102")).Prices);

        // Constructor 1 [1, 2] where a list or a [CborList] record stands: another datum, not that list.
        AssertRefused(Assert.Throws<CborDecodeException>(() => PlutusListDatum.Read(Convert.FromHexString("D87982D87A820102820304"))),
            "Chrysalis.Codec.Test.PlutusListDatum.Prices", 3, "array", "semantic tag");
        AssertRefused(Assert.Throws<CborDecodeException>(() => PlutusListDatum.Read(Convert.FromHexString("D87982820102D87A820304"))),
            "Chrysalis.Codec.Test.PlutusListDatum.Pair", 6, "array", "semantic tag");
        AssertRefused(Assert.Throws<CborDecodeException>(() => PlutusListValue.Read(Convert.FromHexString("D87981D87A820102"))),
            "Chrysalis.Codec.Test.PlutusListValue.Prices", 3, "array", "semantic tag");
    }

    [Fact]
    public void PlutusCborListsTakeNoSetTag()
    {
        // conway.cddl's plutus_data has no tag 258, and plutus-core's Data decoder reads a constructor's fields from a bare list header.
        Assert.Equal([1L, 2L], PlutusCborListDatum.Read(Convert.FromHexString("D87981820102")).Prices);
        AssertRefused(Assert.Throws<CborDecodeException>(() => PlutusCborListDatum.Read(Convert.FromHexString("D87981D90102820102"))),
            "Chrysalis.Codec.Test.PlutusCborListDatum.Prices", 3, "array", "semantic tag");
        AssertRefused(Assert.Throws<CborDecodeException>(() => AnyAlt.Read(Convert.FromHexString("D879D9010280"))),
            "Chrysalis.Codec.Test.AnyAlt.Fields", 2, "array", "semantic tag");
    }

    [Fact]
    public void PlutusCborListSetTagIsWrittenButNotReadBack()
    {
        // Serialize writes the set tag of a list built with hasSetTag: true; Create reads back the bytes it writes, so it refuses them as Read does.
        CborList<long> prices = CborList.Create([1L], hasSetTag: true);
        byte[] written = CborSerializer.Serialize(new PlutusCborListDatum(prices));
        Assert.Equal("D87981D901028101", Convert.ToHexString(written));
        AssertRefused(Assert.Throws<CborDecodeException>(() => PlutusCborListDatum.Read(written)),
            "Chrysalis.Codec.Test.PlutusCborListDatum.Prices", 3, "array", "semantic tag");
        AssertRefused(Assert.Throws<CborDecodeException>(() => PlutusCborListDatum.Create(prices)),
            "Chrysalis.Codec.Test.PlutusCborListDatum.Prices", 3, "array", "semantic tag");
    }
}

[PlutusData(0)]
public partial record PlutusBytesDatum([CborOrder(0)] byte[] Owner) : CborRecord;

[PlutusData(0)]
public partial record PlutusListDatum([CborOrder(0)] List<long> Prices, [CborOrder(1)] PlutusPair Pair) : CborRecord;

[PlutusData(0)]
public partial record PlutusCborListDatum([CborOrder(0)] CborList<long> Prices) : CborRecord;

[CborSerializable, CborList]
public partial record PlutusPair([CborOrder(0)] long A, [CborOrder(1)] long B) : CborRecord;

[CborSerializable, CborConstr(0)]
public readonly partial record struct PlutusListValue : ICborType
{
    [CborOrder(0)] public partial List<long> Prices { get; }
}
