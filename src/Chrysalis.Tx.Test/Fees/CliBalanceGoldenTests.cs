using System.Text.Json;
using Chrysalis.Codec;
using Chrysalis.Codec.Extensions.Cardano.Core.Common;
using Chrysalis.Codec.Extensions.Cardano.Core.Transaction;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Fees;
using Chrysalis.Tx.Models.Cbor;
using Xunit;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Test.Fees;

/// <summary>
/// Item 26's offline half (plan 5.4, D9): the builder's fees and changes that a devnet run recorded as numbers
/// (<c>TestData/devnet/balance.json</c>), rebuilt on a fixed address of the same length and held to the cli's recorded numbers.
/// The cli numbers are from <c>transaction build --witness-override</c> with one less than the signed transaction's key-witness count, because the cli's build prices the override plus one witness;
/// its plain build prices one witness more than the signed transaction carries (its fee is kept as <c>_cli_plain_fee</c>).
/// </summary>
public sealed class CliBalanceGoldenTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    private static readonly string[] Words = ["Equal", "BuilderLower", "BuilderHigher"];
    private static readonly byte[] Wallet = [0x60, .. Enumerable.Repeat((byte)7, 28)];

    [Theory]
    [InlineData("b1")]
    [InlineData("b2")]
    [InlineData("b3")]
    public async Task TheBuilderRebuildsTheRecordedRow(string row)
    {
        using JsonDocument file = Load();
        JsonElement facts = file.RootElement;
        ProtocolParams pp = fixture.Pp(fixture.Row("F01")) with { MinFeeA = Fact(facts, "fee_a"), MinFeeB = Fact(facts, "fee_b"), AdaPerUTxOByte = Fact(facts, "utxo_cost_per_byte") };
        ResolvedInput input = new(TransactionInput.Create(new TxId(new byte[32]), Fact(facts, row + "_input_index")),
            PostAlonzoTransactionOutput.Create(new Address(Wallet), Lovelace.Create(Fact(facts, row + "_input_lovelace"))));
        string address = WalletAddress.FromBytes(Wallet).ToBech32();
        PostMaryTransaction built = await new TxBuilder(new CliSnapshotProvider(pp, [input])).AddInput(input).PayLovelace(address, 2_000_000).SetChangeAddress(address).Complete();
        ulong fee = built.Body.Fee, change = built.Body.Outputs.Last().Amount().Lovelace(), cliFee = Fact(facts, row + "_cli_fee"), cliChange = Fact(facts, row + "_cli_change");
        // The shape, the recorded builder numbers, and the fee priced for the recorded number of key witnesses.
        Assert.Equal(Fact(facts, row + "_inputs"), (ulong)built.Body.Inputs.Count());
        Assert.Equal(Fact(facts, row + "_outputs"), (ulong)built.Body.Outputs.Count());
        Assert.Equal(Fact(facts, row + "_builder_fee"), fee);
        Assert.Equal(Fact(facts, row + "_builder_change"), change);
        Assert.Equal(fee, FeeEngine.MinFee(BuilderFeeTests.Sign(built, (int)Fact(facts, row + "_key_witnesses")), pp));
        // Their relation to the cli's: one input and one payment, so the totals agree. Where the width of the change does not matter the two are equal;
        // at 2^32 - 1 the cli's fee may be higher by the four extra bytes of a wider change.
        Assert.Equal(fee + change, cliFee + cliChange);
        ulong gap = cliFee - fee;
        Assert.True(row == "b3" ? cliFee >= fee && (gap == 0 || gap == 4 * Fact(facts, "fee_a")) : gap == 0);
        Assert.Equal(gap == 0 ? "Equal" : "BuilderLower", facts.GetProperty(row + "_relation").GetString());
    }

    [Fact]
    public void TheRecordedFileHoldsOnlyNumbersAndWords()
    {
        using JsonDocument file = Load();
        int rows = 0;
        foreach (JsonProperty property in file.RootElement.EnumerateObject())
        {
            Assert.Matches("^[a-z][a-z0-9_]*$", property.Name);
            Assert.True(property.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False
                || (property.Value.ValueKind == JsonValueKind.String && Words.Contains(property.Value.GetString()!))
                || (property.Value.ValueKind == JsonValueKind.Array && property.Value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.Number)));
            rows += property.Name.EndsWith("_relation", StringComparison.Ordinal) ? 1 : 0;
        }
        Assert.Equal(3, rows);
    }

    private static ulong Fact(JsonElement facts, string key) => facts.GetProperty(key).GetUInt64();

    private static JsonDocument Load() => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "devnet", "balance.json")));
}
