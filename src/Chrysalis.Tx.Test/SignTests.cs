using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Fees;
using Chrysalis.Wallet.Models.Keys;
using Xunit;

namespace Chrysalis.Tx.Test;

/// <summary>Signing what CompleteAsync gives, the witness the keys create, and the UTxOs a transaction creates.</summary>
public sealed class SignTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    private static readonly byte[] PaymentAddress = [0x60, .. new byte[28]];

    [Fact]
    public async Task CompleteAsync_ThenSign()
    {
        Transaction completed = await Completed();
        PrivateKey key = Key(1);
        Transaction signed = completed.Sign(key);
        PostMaryTransaction modern = Assert.IsType<PostMaryTransaction>(signed.Value);
        VKeyWitness witness = Assert.Single(modern.Witnesses.VKeyWitnesses!.Value);
        Assert.Equal(Hex(completed.CreateWitness(key)), Hex(witness));
        Assert.Equal(completed.Id, signed.Id);
    }

    [Fact]
    public async Task CreateWitness_ThenAddWitnesses_GivesTheBytesOfSign()
    {
        Transaction completed = await Completed();
        PrivateKey key = Key(1);
        Transaction added = completed.AddWitnesses([completed.CreateWitness(key)]);
        Assert.Equal(completed.Sign(key).ToCbor(), added.ToCbor());
    }

    // Sign(k1, k2) gives the bytes of AddWitnesses over the two CreateWitness results.
    [Fact]
    public async Task SignWithTwoKeys_GivesTheBytesOfAddWitnessesOverTheTwoCreatedWitnesses()
    {
        Transaction completed = await Completed();
        PrivateKey first = Key(1);
        PrivateKey second = Key(2);
        Transaction added = completed.AddWitnesses([completed.CreateWitness(first), completed.CreateWitness(second)]);
        Assert.Equal(added.ToCbor(), completed.Sign(first, second).ToCbor());
        VKeyWitness[] witnesses = [.. Assert.IsType<PostMaryTransaction>(added.Value).Witnesses.VKeyWitnesses!.Value];
        Assert.Equal(2, witnesses.Length);
    }

    // From protocol version 9 a node cannot decode an empty key witness list: adding no witness to an unsigned transaction leaves it as it is.
    [Fact]
    public async Task AddWitnesses_OfNone_LeavesAnUnsignedTransactionAsItIs()
    {
        Transaction completed = await Completed();
        Assert.Equal(completed.ToCbor(), completed.AddWitnesses([]).ToCbor());
    }

    [Fact]
    public async Task GetOutputUtxos_ReferToTheIdAndTheIndexOfEachOutput()
    {
        Transaction completed = await Completed();
        TxId id = completed.Id;
        TransactionOutput[] outputs = [.. completed.Body.Outputs];
        Assert.True(outputs.Length > 1);

        IReadOnlyList<ResolvedInput> utxos = completed.GetOutputUtxos();
        Assert.Equal(outputs.Length, utxos.Count);
        for (int index = 0; index < utxos.Count; index++)
        {
            Assert.Equal(id, utxos[index].Outref.TransactionId);
            Assert.Equal((ulong)index, utxos[index].Outref.Index);
            Assert.Equal(Convert.ToHexString(outputs[index].Raw.Span), Convert.ToHexString(utxos[index].Output.Raw.Span));
        }
    }

    private async Task<Transaction> Completed()
    {
        ResolvedInput funds = Utxo(1, 30_000_000);
        string address = CliSnapshotProvider.Bech32(funds.Output);
        return await new TxBuilder(new CliSnapshotProvider(fixture.Pp(fixture.Row("F01")), [funds])).AddInput(funds).SetChangeAddress(address)
            .PayLovelace(address, 2_000_000).CompleteAsync(TestContext.Current.CancellationToken);
    }

    // A key made from one repeated byte.
    private static PrivateKey Key(byte seed) => new([.. Enumerable.Repeat(seed, 32)], new byte[32]);

    private static ResolvedInput Utxo(byte id, ulong coin) => new(TransactionInput.Create(new TxId([.. Enumerable.Repeat(id, 32)]), 0),
        PostAlonzoTransactionOutput.Create(AddressBytes.Create(PaymentAddress), Lovelace.Create(coin)));

    private static string Hex<T>(T value) where T : ICborType => Convert.ToHexStringLower(CborSerializer.Serialize(value));
}
