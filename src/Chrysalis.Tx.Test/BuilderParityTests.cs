using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Fees;
using Xunit;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Test;

/// <summary>
/// The transaction builders agree with each other on what a transaction carries.
/// </summary>
public sealed class BuilderParityTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    private static readonly byte[] OwnAddress = [0x60, .. new byte[28]];
    private static readonly byte[] OtherAddress = [0x60, .. Enumerable.Repeat((byte)2, 28)];

    // A validity start of slot zero is a start: the body carries it, as the other builder's SetValidityIntervalStart(0) does.
    [Fact]
    public async Task Template_WritesAValidityStartOfZero()
    {
        ResolvedInput funds = new(TransactionInput.Create(new TxId([1, .. new byte[31]]), 0),
            PostAlonzoTransactionOutput.Create(Address.Create(OwnAddress), Lovelace.Create(30_000_000)));
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(fixture.Pp(fixture.Row("F01")), [funds]))
            .SetChangeAddress(WalletAddress.FromBytes(OwnAddress).ToBech32()).AddStaticParty("payee", WalletAddress.FromBytes(OtherAddress).ToBech32())
            .AddInput((options, _) => options.Utxo = funds).SetValidFrom(0)
            .AddOutput((options, _, _) => { options.To = "payee"; options.Amount = Lovelace.Create(5_000_000); }).Build();
        PostMaryTransaction tx = Assert.IsType<PostMaryTransaction>((await template(0)).Value);
        ConwayTransactionBody body = Assert.IsType<ConwayTransactionBody>(tx.Body.Value);
        Assert.Equal(0UL, body.ValidityIntervalStart);
    }
}
