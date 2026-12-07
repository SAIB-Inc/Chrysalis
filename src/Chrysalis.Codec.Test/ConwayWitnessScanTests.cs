using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Test;

/// <summary>Pins what the Conway block's witness getter refuses and accepts, so its one-walk read keeps every ledger rule.</summary>
public class ConwayWitnessScanTests
{
    private static readonly string[] Forms = ["definite", "open-ended"];

    // Each witness-set item below breaks one ledger rule, in the words the transaction path's tests assert.
    private static readonly (string Item, string Expected)[] Rules =
    [
        ("A1088100", "field key valid"),
        ("A2008100008100", "unique field key"),
        .. "01234567".Select(key => ($"A10{key}80", "nonempty")),
        .. "0123467".Select(key => ($"A10{key}D9010280", "nonempty")),
        ("A1009FFF", "nonempty"),
        ("A100D901029FFF", "nonempty"),
        ("A105A0", "nonempty"),
        ("A105BFFF", "nonempty"),
        ("A100D81880", "nonempty"),
        ("A100D8188100", "nonempty"),
        ("A100F6", "nonempty"),
        ("A100F7", "nonempty"),
        ("421122", "map with integer field keys"),
        ("A1616180", "map with integer field keys"),
    ];

    public static TheoryData<string, string, string> EveryRuleInBothForms()
    {
        TheoryData<string, string, string> rows = [];
        foreach ((string item, string expected) in Rules)
        {
            foreach (string form in Forms)
            {
                rows.Add(form, item, expected);
            }
        }
        return rows;
    }

    public static TheoryData<string> ValidLists() =>
        ["80", "9FFF", "82A0A0", "9FA0A0FF", "D9010282A0A0", "81BF008100FF", "9FBF008100FFA0FF", FixtureWitnessList()];

    [Theory]
    [MemberData(nameof(EveryRuleInBothForms))]
    public void EveryWitnessRuleFiresThroughTheBlockGetter(string form, string item, string expected)
    {
        // The broken item is the second of the list, so both walks of the list reach it after a good first item.
        ConwayBlock block = ConwayBlock.Read(BlockWith(form == "definite" ? $"82A0{item}" : $"9FA0{item}FF"));
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => block.TransactionWitnessSets);
        Assert.Contains(expected, error.Expected, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("A1088100", "field key valid")]
    [InlineData("A10080", "nonempty")]
    public void WitnessRulesFireInATaggedList(string item, string expected)
    {
        ConwayBlock block = ConwayBlock.Read(BlockWith($"D9010282A0{item}"));
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => block.TransactionWitnessSets);
        Assert.Contains(expected, error.Expected, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(ValidLists))]
    public void ValidListsReadAsCborListDoes(string list)
    {
        byte[] wire = Convert.FromHexString(list);
        CborList<PostAlonzoTransactionWitnessSet> plain = CborList<PostAlonzoTransactionWitnessSet>.Read(wire);
        CborList<PostAlonzoTransactionWitnessSet> viaBlock = ConwayBlock.Read(BlockWith(list)).TransactionWitnessSets;
        Assert.Equal(wire, viaBlock.Raw.ToArray());
        Assert.Equal(plain.Raw.ToArray(), viaBlock.Raw.ToArray());
        Assert.Equal(plain.Count, viaBlock.Count);
        Assert.Equal(plain.IsIndefinite, viaBlock.IsIndefinite);
        Assert.Equal(plain.HasSetTag, viaBlock.HasSetTag);
    }

    [Theory]
    [InlineData("A0")]
    [InlineData("D81880")]
    public void ListHeadChecksStay(string list)
    {
        ConwayBlock block = ConwayBlock.Read(BlockWith(list));
        _ = Assert.Throws<CborDecodeException>(() => block.TransactionWitnessSets);
    }

    [Theory]
    [InlineData("85808082A0FFA080")]
    [InlineData("8580809FA0A080")]
    public void MalformedWitnessFieldIsRefusedAtBlockRead(string block) =>
        _ = Assert.Throws<SAIB.Cbor.CborException>(() => ConwayBlock.Read(Convert.FromHexString(block)));

    // A Conway block of five fields, with an empty header, bodies, auxiliary data and invalid list around the witness list.
    private static byte[] BlockWith(string witnessList) => Convert.FromHexString($"858080{witnessList}A080");

    // The witness list of the Conway fixture block, cut out with the reader so no code under test finds it.
    private static string FixtureWitnessList()
    {
        byte[] block = Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "conway.block")).Trim());
        CborReader reader = new(block);
        reader.ReadBeginArray();
        _ = reader.ReadSize();
        reader.SkipDataItem();
        reader.SkipDataItem();
        return Convert.ToHexString(reader.ReadDataItem());
    }
}
