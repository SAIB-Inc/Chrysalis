using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Network.Cbor.LocalTxSubmit;
using Chrysalis.Network.Cbor.LocalTxSubmit.Failures;
using Xunit;

namespace Chrysalis.Network.Tests;

// Provenance (Apache-2.0): the rows of Fixtures/Rejections/conway.json are printed by testgen-hs 11.0.1.0 (49c99425), which runs the
// ledger's and consensus's own code of cardano-node 11.0.1 (cardano-ledger 226b002d5b): cbor is the node's encoding of a whole reason,
// text the ledger's Show of it. The fixture's header names the commands, the archive's sha256 and how each row was picked.
// The Dijkstra reason is ouroboros-consensus release-ouroboros-consensus-6.0.0.0 (11b9ebb2), ouroboros-consensus-cardano/golden/cardano/
// QueryVersion3/CardanoNodeToClientVersion20/ApplyTxErr_Dijkstra (sha256 16fb1b3a31428bb6d05678d02994c73938949aa86ce8f543105212ea808a069f).
public sealed partial class RejectionFailureTests
{
    private const string DijkstraGolden = "81820781820182028200820182018206581ce0a714319812c3f773ba04ec5d6b3ffcd5aad85006805b047b082541";

    // UTXO 9, which no rule raises since Babbage, and UTXO 22, raised only below protocol version 11, are left raw.
    private static readonly string[] RawConstructors = ["OutputTooSmallUTxO", "BabbageNonDisjointRefInputs"];

    public static TheoryData<string> TypedRows => [.. TypedNames()];

    public static TheoryData<string> RawRows => [.. RawConstructors];

    // Each constructor reads as its type, found by the constructor's name in the ledger's text, with its own bytes, and every list
    // and map in it can be gone through.
    [Theory]
    [MemberData(nameof(TypedRows))]
    public void EveryFailureReadsAsItsType(string name)
    {
        Row row = Find("rows", name);
        Assert.Matches($@"\b{name}\b", row.Text);
        TransactionFailure failure = Assert.Single(Failures(row.Reason));
        Assert.Equal(TypeName(name), failure.GetType().Name);
        // A UTXO failure in Conway is [[6, [[1, [0, failure]]]]]: its own bytes follow the eight of the wrappers.
        Assert.Equal(row.Reason[8..], failure.Raw.ToArray());
        GoThrough(failure);
    }

    // The rows name every failure this version types once: each derived from a rule's type, so neither EraMismatch nor UnknownFailure.
    [Fact]
    public void TheRowsNameEveryTypedFailureOnce()
    {
        string[] types = [.. typeof(TransactionFailure).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && type.BaseType != typeof(TransactionFailure) && type.IsSubclassOf(typeof(TransactionFailure)))
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal)];
        string[] rows = [.. TypedNames().Select(TypeName).Order(StringComparer.Ordinal)];
        Assert.Equal(types, rows);
    }

    // No two values of a pair are swapped. The ledger prints a Mismatch as {supplied: x, expected: y} (cardano-ledger-core,
    // BaseTypes.hs:797-802 at 226b002d5b), whatever its order on the wire, and a pair that is none in its constructor's order,
    // which the constructor's comments name, supplied first (cardano-ledger-conway, Rules/Utxo.hs:124-154 at 226b002d5b).
    [Theory]
    [InlineData("MaxTxSizeUTxO")]
    [InlineData("FeeTooSmallUTxO")]
    [InlineData("ValueNotConservedUTxO")]
    [InlineData("ExUnitsTooBigUTxO")]
    [InlineData("WrongNetworkInTxBody")]
    [InlineData("TooManyCollateralInputs")]
    [InlineData("OutputTooBigUTxO")]
    [InlineData("InsufficientCollateral")]
    [InlineData("IncorrectTotalCollateralField")]
    public void SuppliedAndExpectedAreTheLedgers(string name)
    {
        Row row = Find("rows", name);
        (decimal[] Supplied, decimal[] Expected) read = Assert.Single(Failures(row.Reason)) switch
        {
            MaxTxSize failure => ([failure.Supplied], [failure.Expected]),
            FeeTooSmall failure => ([failure.Supplied], [failure.Expected]),
            ValueNotConserved failure => ([failure.Consumed.Lovelace], [failure.Produced.Lovelace]),
            ExUnitsTooBig failure => ([failure.Supplied.Mem, failure.Supplied.Steps], [failure.Expected.Mem, failure.Expected.Steps]),
            WrongNetworkInTxBody failure => ([failure.Supplied], [failure.Expected]),
            TooManyCollateralInputs failure => ([failure.Supplied], [failure.Expected]),
            OutputTooBig failure => ([failure.Outputs.First().Supplied], [failure.Outputs.First().Expected]),
            InsufficientCollateral failure => ([failure.Supplied], [failure.Expected]),
            IncorrectTotalCollateralField failure => ([failure.Supplied], [failure.Expected]),
            _ => throw new InvalidOperationException($"{name} reads as no failure with a supplied and an expected value."),
        };
        // Each side is read from the start of its part of the text: a Mismatch's supplied value before ", expected: " and its expected
        // value after it; a pair that is no Mismatch has no such mark, and its expected value follows its supplied value.
        int mark = row.Text.IndexOf(", expected: ", StringComparison.Ordinal);
        decimal[] supplied = Numbers(mark < 0 ? row.Text : row.Text[..mark]);
        decimal[] expected = mark < 0 ? supplied[read.Supplied.Length..] : Numbers(row.Text[mark..]);
        Assert.Equal(supplied[..read.Supplied.Length], read.Supplied);
        Assert.Equal(expected[..read.Expected.Length], read.Expected);
        Assert.NotEqual(read.Supplied, read.Expected);
    }

    // A failure of an era or with a tag this version does not type is an UnknownFailure with the era and its own bytes.
    [Theory]
    [InlineData(DijkstraGolden, Era.Dijkstra)]
    [InlineData("81820681810a", Era.Conway)] // SYNTHETIC: [[6, [[10]]]], a LEDGER tag Conway does not have
    [InlineData("818206818201820081181e", Era.Conway)] // SYNTHETIC: [[6, [[1, [0, [30]]]]]], a UTXO tag Conway does not have
    public void AnUnknownFailureKeepsItsBytes(string hex, Era era) => AssertUnknown(Convert.FromHexString(hex), era);

    [Theory]
    [MemberData(nameof(RawRows))]
    public void AFailureLeftRawKeepsItsBytes(string name) => AssertUnknown(Find("rows", name).Reason, Era.Conway);

    // A typed failure beside one left raw, in one reason as a node sends several: [[6, [a, b]]], made of two rows' failures.
    [Fact]
    public void AKnownFailureBesideAnUnknownStaysTyped()
    {
        byte[] known = Find("rows", "FeeTooSmallUTxO").Reason;
        byte[] unknown = Find("rows", "BabbageNonDisjointRefInputs").Reason;
        Assert.Collection(Failures([0x81, 0x82, 0x06, 0x82, .. known[4..], .. unknown[4..]]),
            failure => Assert.Equal(known[8..], Assert.IsType<FeeTooSmall>(failure).Raw.ToArray()),
            failure =>
            {
                UnknownFailure raw = Assert.IsType<UnknownFailure>(failure);
                Assert.Equal(Era.Conway, raw.Era);
                Assert.Equal(unknown[4..], raw.Raw.ToArray());
            });
    }

    // The lists of a typed failure are read as they are gone through: an input of a shape this version does not know, 0, leaves
    // BadInputs typed and throws in the caller's loop. SYNTHETIC: [[6, [[1, [0, [1, [0]]]]]]].
    [Fact]
    public void AnItemOfAnUnknownShapeThrowsInTheCallersLoop()
    {
        BadInputs failure = Assert.IsType<BadInputs>(Assert.Single(Failures(Convert.FromHexString("818206818201820082018100"))));

        _ = Assert.ThrowsAny<CborDecodeException>(() => GoThrough(failure));
    }

    // The interval's two bounds and the current slot, all different, in the order the ledger prints them: invalidBefore, then
    // invalidHereafter (the derived Show of cardano-ledger-allegra's ValidityInterval, Scripts.hs:117-121 at 226b002d5b), then the slot.
    [Fact]
    public void TheValidityIntervalHoldsTheLedgersSlots()
    {
        Row row = Find("picked", "OutsideValidityIntervalUTxO");
        OutsideValidityInterval failure = Assert.IsType<OutsideValidityInterval>(Assert.Single(Failures(row.Reason)));
        decimal[] slots = [failure.Interval.InvalidBefore.Single(), failure.Interval.InvalidHereafter.Single(), failure.Slot];
        Assert.Equal(Numbers(row.Text), slots);
        Assert.Distinct(slots);
    }

    // A row of the fixture: the ledger's constructor, the node's encoding of the whole reason and the ledger's text of it.
    private sealed record Row(string Name, byte[] Reason, string Text);

    private static Row[] Rows(string array)
    {
        using JsonDocument fixture = JsonDocument.Parse(PreprodFixtures.Read("Rejections", "conway.json"));
        return [.. fixture.RootElement.GetProperty(array).EnumerateArray().Select(ToRow)];
    }

    private static Row ToRow(JsonElement row) =>
        new(row.GetProperty("name").GetString()!, Convert.FromHexString(row.GetProperty("cbor").GetString()!), row.GetProperty("text").GetString()!);

    private static Row Find(string array, string name) => Rows(array).Single(row => row.Name == name);

    private static string[] TypedNames() => [.. Rows("rows").Select(row => row.Name).Where(name => !RawConstructors.Contains(name))];

    private static IReadOnlyList<TransactionFailure> Failures(byte[] reason) => LocalTxSubmissionMessages.RejectTx(new CborAny(reason)).ReadFailures();

    // One failure in [[era, [failure]]]: its own bytes follow the four of the list, the era and the list of failures.
    private static void AssertUnknown(byte[] reason, Era era)
    {
        UnknownFailure unknown = Assert.IsType<UnknownFailure>(Assert.Single(Failures(reason)));
        Assert.Equal(era, unknown.Era);
        Assert.Equal(reason[4..], unknown.Raw.ToArray());
    }

    // A type is named as the ledger's constructor without Conway, Babbage and the rule's suffix; the arms name the others.
    private static string TypeName(string constructor) => constructor switch
    {
        "CollateralContainsNonADA" => "CollateralContainsNonAda",
        _ => Affixes().Replace(constructor, ""),
    };

    // The numbers of a ledger's text in order, none in its wrappers' names (ConwayApplyTxError, Conway.hs:50-51 at 226b002d5b);
    // a network is its number on the wire, Testnet 0 and Mainnet 1 (cardano-ledger-core, BaseTypes.hs:836-842 at 226b002d5b).
    private static decimal[] Numbers(string text) => [.. Values().Matches(text).Select(Number)];

    private static decimal Number(Match match) => match.Value switch
    {
        "Testnet" => 0,
        "Mainnet" => 1,
        _ => decimal.Parse(match.Value, CultureInfo.InvariantCulture),
    };

    // Goes through every list and map of a failure, and of the records of the failures' namespace in it, as a user's loop would:
    // an item of a shape this version does not know throws here.
    private static void GoThrough(object? value)
    {
        if (value is IEnumerable items)
        {
            foreach (object? item in items)
            {
                GoThrough(item);
            }
        }
        else if (value is not null && value.GetType().Namespace == typeof(TransactionFailure).Namespace)
        {
            foreach (PropertyInfo property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                GoThrough(property.GetValue(value));
            }
        }
    }

    [GeneratedRegex("^(?:Conway|Babbage)|(?:UTxO|UTXOW|DELEG|POOL)$")]
    private static partial Regex Affixes();

    [GeneratedRegex(@"-?\d+|\b(?:Testnet|Mainnet)\b")]
    private static partial Regex Values();
}
