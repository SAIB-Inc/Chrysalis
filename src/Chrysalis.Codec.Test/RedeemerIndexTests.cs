using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Test;

/// <summary>
/// Pins which redeemer <c>InputExtensions.Redeemer</c> returns. The ledger rule behind every expected entry (a hex literal): a
/// transaction's inputs are a set ordered by transaction id bytes, then index as a number, and a Spend redeemer (tag 0) is keyed
/// by the input's position in that order. Every fixture lists its inputs out of that order on the wire.
/// </summary>
public class RedeemerIndexTests
{
    // Spend 0 and Mint 0 with data 101 and 100, and the Spend 0 entry of the map form (tag and index of the key, then the value).
    private const string Mint0 = "8401001864820100";
    private const string Spend0 = "8400001865820100";

    // Redeemer entry [tag, index, data, ex_units] with ex_units [1, 0].
    private static string Entry(int tag, int index, int data) => $"84{tag:X2}{index:X2}18{data:X2}820100";

    private static string List(params string[] entries) => $"{0x80 + entries.Length:X2}{string.Concat(entries)}";

    private static TransactionInput Input(int id, int index) => TransactionInput.Create(new TxId([.. Enumerable.Repeat((byte)id, 32)]), (ulong)index);

    private static (string Body, string Witness) Tx(string redeemers, params TransactionInput[] inputs) =>
        ($"A300{0x80 + inputs.Length:X2}{string.Concat(inputs.Select(input => Convert.ToHexString(input.Raw.Span)))}01800200", $"A105{redeemers}");

    private static ConwayBlock BlockOf(params (string Body, string Witness)[] txs) => ConwayBlock.Read(Convert.FromHexString(
        $"8580{0x80 + txs.Length:X2}{string.Concat(txs.Select(tx => tx.Body))}{0x80 + txs.Length:X2}{string.Concat(txs.Select(tx => tx.Witness))}A080"));

    private static string? Resolve(TransactionInput input, ConwayBlock block) =>
        input.Redeemer(block) is RedeemerEntry entry ? Convert.ToHexString(entry.Raw.Span) : null;

    // F1. Ledger rule: Set TxIn is ordered by TxId, then TxIx, and each input has its own position (cardano-ledger Alonzo/UTxO.hs:400-410
    // getSpendingScriptsNeeded numbers inputsTxBodyL from 0; Ledger/TxIn.hs:70-71 derived Ord TxIn). Ledger order of tx 1: (11,0) (11,1) (22,0).
    [Theory]
    [InlineData(0x11, 0, "8400001864820100")]
    [InlineData(0x11, 1, "8400011865820100")]
    [InlineData(0x22, 0, "8400021866820100")]
    public void TwoOutputsOfOneTransactionEachGetTheirOwnRedeemer(int id, int index, string expected)
    {
        ConwayBlock block = BlockOf(
            Tx(List(Entry(0, 0, 200)), Input(0x33, 0)),
            Tx(List(Entry(0, 0, 100), Entry(0, 1, 101), Entry(0, 2, 102)), Input(0x22, 0), Input(0x11, 1), Input(0x11, 0)));
        Assert.Equal(expected, Resolve(Input(id, index), block));
    }

    // F2. Ledger rule: TxIx is a Word16 compared as a number, so index 10 follows index 9 (Ledger/BaseTypes.hs:925; TxIn.hs:70-71).
    [Theory]
    [InlineData(0, "8400001864820100")]
    [InlineData(1, "8400011865820100")]
    [InlineData(2, "8400021866820100")]
    [InlineData(9, "840009186D820100")]
    [InlineData(10, "84000A186E820100")]
    [InlineData(11, "84000B186F820100")]
    public void MoreThanTenInputsOfOneTransactionAreOrderedByNumber(int index, string expected)
    {
        int[] wire = [11, 3, 10, 0, 7, 2, 9, 1, 5, 8, 4, 6];
        ConwayBlock block = BlockOf(Tx(List([.. Enumerable.Range(0, 12).Select(position => Entry(0, position, 100 + position))]), [.. wire.Select(i => Input(0x11, i))]));
        Assert.Equal(expected, Resolve(Input(0x11, index), block));
    }

    // F3. Ledger rule: a redeemer is keyed by (tag, index) and a Spend input looks up (Spend, position) only (formal spec
    // Conway/Specification/Script/Validation.lagda.md:27-40 rdptr and indexedRdmrs; conway.cddl:785-799, redeemer_tag 0 = spend).
    // Rows: list and map with Mint 0 before Spend 0, a Mint 0 alone (no Spend redeemer, so none), and a Spend 0 alone.
    [Theory]
    [InlineData("82" + Mint0 + Spend0, Spend0)]
    [InlineData("A2820100821864820100820000821865820100", Spend0)]
    [InlineData("81" + Mint0, null)]
    [InlineData("81" + Spend0, Spend0)]
    public void OnlyASpendRedeemerAnswersASpendInput(string redeemers, string? expected) =>
        Assert.Equal(expected, Resolve(Input(0x11, 0), BlockOf(Tx(redeemers, Input(0x11, 0)))));

    // F4. Ledger rule: an input outside the transaction's input set has no position, so no redeemer (formal spec
    // Validation.lagda.md:39-40: indexedRdmrs is nothing when rdptr is nothing).
    [Fact]
    public void AnInputOfNoTransactionInTheBlockHasNoRedeemer() =>
        Assert.Null(Resolve(Input(0x22, 5), BlockOf(Tx(List(Entry(0, 0, 100)), Input(0x11, 0)))));

    // F5. Ledger rule: a transaction's inputs are a Set TxIn (as for F1), so an input a body lists twice (one before Conway may) is one input:
    // wire (11,0) (11,0) (22,0) is the set (11,0) (22,0), and (22,0) is at position 1. Rows: list form, and map form at a position above 0.
    [Theory]
    [InlineData("82" + "8400001864820100" + "8400011865820100")]
    [InlineData("A2820000821864820100820001821865820100")]
    public void AnInputListedTwiceCountsOnce(string redeemers) =>
        Assert.Equal("8400011865820100", Resolve(Input(0x22, 0), BlockOf(Tx(redeemers, Input(0x11, 0), Input(0x11, 0), Input(0x22, 0)))));

    // Entries reads the list form as it is and joins each key and value of the map form into one entry, in wire order.
    [Theory]
    [InlineData("82" + Mint0 + Spend0)]
    [InlineData("A2820100821864820100820000821865820100")]
    public void EntriesReadBothFormsAsOneList(string redeemers)
    {
        string[] expected = [Mint0, Spend0];
        Assert.Equal(expected, Redeemers.Read(Convert.FromHexString(redeemers)).Entries().Select(entry => Convert.ToHexString(entry.Raw.Span)));
    }

    // The comparer, signs from the ledger rule (derived Ord TxIn: TxId bytes unsigned, then TxIx as a number; Ledger/TxIn.hs:70-71, BaseTypes.hs:925).
    [Theory]
    [InlineData(0x11, 2, 0x11, 10, -1)]
    [InlineData(0x11, 10, 0x22, 0, -1)]
    [InlineData(0x22, 0, 0x11, 10, 1)]
    [InlineData(0x80, 0, 0x7F, 0, 1)]
    [InlineData(0x11, 2, 0x11, 2, 0)]
    public void InputsAreOrderedByIdBytesThenIndexAsANumber(int idA, int indexA, int idB, int indexB, int sign) =>
        Assert.Equal(sign, Math.Sign(TransactionInputComparer.Instance.Compare(Input(idA, indexA), Input(idB, indexB))));
}
