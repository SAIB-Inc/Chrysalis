using System.Text.Json;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Models.Cbor;
using Xunit;

namespace Chrysalis.IntegrationTests;

/// <summary>What DevnetChain enforces without a node (plan 5.1 and 5.2): the output it spends, what it leaves at the wallet, and what its facts and refusals may hold.</summary>
public sealed class DevnetChainSafetyRcTests
{
    private static readonly byte[] Wallet = [0x60, .. Enumerable.Repeat((byte)7, 28)];

    /// <summary>The funds are the largest ADA-only output of at least 1,000,000 ADA, never the collateral; with none, the selection stops.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public void TheFundsAreNeverTheCollateralOrAnOutputUnderTheFloor()
    {
        ResolvedInput collateral = Utxo(1, 3 * DevnetChain.Floor), under = Utxo(2, DevnetChain.Floor - 1), large = Utxo(3, 2 * DevnetChain.Floor), small = Utxo(4, DevnetChain.Floor);
        Assert.Equal(Convert.ToHexString(large.Outref.TransactionId.AsSpan()), Convert.ToHexString(DevnetChain.SelectFunds([under, collateral, large, small], collateral.Outref).Outref.TransactionId.AsSpan()));
        Assert.Equal(Convert.ToHexString(small.Outref.TransactionId.AsSpan()), Convert.ToHexString(DevnetChain.SelectFunds([under, collateral, small], collateral.Outref).Outref.TransactionId.AsSpan()));
        // The devnet before its funding line: 1,000 ADA and the 5 ADA collateral.
        _ = Assert.Throws<InvalidOperationException>(() => DevnetChain.SelectFunds([Utxo(5, 1_000_000_000), Utxo(6, 5_000_000), collateral], collateral.Outref));
    }

    /// <summary>One output above the floor is the main change; every other ADA-only output is under 5 ADA or at least 2,000 ADA, so the base tests' selection never meets it.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public void TheLeftoversKeepTheWalletTidy()
    {
        byte[] other = [0x60, .. Enumerable.Repeat((byte)8, 28)];
        Assert.True(DevnetChain.IsTidy([Output(DevnetChain.Floor + 5), Output(4_999_999), Output(2_000_000_000), Output(7)], Wallet, requireMain: true));
        Assert.True(DevnetChain.IsTidy([Output(DevnetChain.Floor + 5), Output(5_000_000, other)], Wallet, requireMain: true));
        Assert.True(DevnetChain.IsTidy([Output(3_000_000)], Wallet, requireMain: false));
        Assert.False(DevnetChain.IsTidy([Output(DevnetChain.Floor + 5), Output(5_000_000)], Wallet, requireMain: true));
        Assert.False(DevnetChain.IsTidy([Output(DevnetChain.Floor + 5), Output(1_999_999_999)], Wallet, requireMain: true));
        Assert.False(DevnetChain.IsTidy([Output(DevnetChain.Floor + 5), Output(DevnetChain.Floor + 6)], Wallet, requireMain: true));
        Assert.False(DevnetChain.IsTidy([Output(3_000_000)], Wallet, requireMain: true));
        Assert.False(DevnetChain.IsTidy([Output(DevnetChain.Floor)], Wallet, requireMain: false));
    }

    /// <summary>A facts file holds integers, flags, words of a closed list and tag paths under plain keys; a refusal gives its constructor tags and nothing of its payload.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public void TheFactsAndRefusalsHoldNumbersWordsAndTagsOnly()
    {
        RcFacts facts = new("safety");
        facts.Set("count", 3);
        facts.Set("fee", 170_000UL);
        facts.Set("flag", true);
        facts.Set("relation", FactWord.BuilderLower);
        facts.Set("path", [1, 0, 6]);
        using JsonDocument document = JsonDocument.Parse(facts.Render());
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            Assert.True(property.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False
                || (property.Value.ValueKind == JsonValueKind.String && Enum.GetNames<FactWord>().Contains(property.Value.GetString()!))
                || (property.Value.ValueKind == JsonValueKind.Array && property.Value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.Number)));
        }
        _ = Assert.Throws<ArgumentException>(() => facts.Set("Tx Id", 1));
        // The node's reason in diagnostic text, with the failure list of stated or open length and a value that is itself a list.
        int[] expected = [1, 0, 6];
        Assert.Equal(expected, DevnetChain.TagPath("Rejected in era 6: [[1, [0, [6, 1000, 2000]]]]"));
        Assert.Equal(expected, DevnetChain.TagPath("Rejected in era 6: [_ [1, [0, [6, [1000, {h'00': 1}], 2000]]], [1, [0, [5, 1]]]]"));
        Assert.Empty(DevnetChain.TagPath("Era mismatch: the transaction is for Conway (6), but the node's ledger is in Babbage (5)."));
    }

    private static ResolvedInput Utxo(byte id, ulong lovelace) => new(TransactionInput.Create(new TxId((byte[])[.. Enumerable.Repeat(id, 32)]), 0), Output(lovelace));

    private static TransactionOutput Output(ulong lovelace, byte[]? to = null) => PostAlonzoTransactionOutput.Create(new Address(to ?? Wallet), Lovelace.Create(lovelace));
}
