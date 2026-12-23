using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Fees;
using Chrysalis.Wallet;
using Chrysalis.Wallet.Models.Keys;
using Chrysalis.Wallet.Utils;
using Xunit;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Test;

/// <summary>Sign(wallet): the payment witness always, the stake witness where the body names the stake key hash through a certificate, a withdrawal or the required signers, and never for a vote.</summary>
public sealed class SignWalletTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    private static readonly string SpentTxId = string.Concat(Enumerable.Repeat("ab", 32));
    private static readonly string ActionId = string.Concat(Enumerable.Repeat("EF", 32));
    private static readonly string OtherHash = string.Concat(Enumerable.Repeat("09", 28));
    private static readonly byte[] PayeeAddress = [0x60, .. Enumerable.Repeat((byte)2, 28)];

    // The transaction input [SpentTxId, 0].
    private static readonly string Input = "825820" + SpentTxId + "00";

    // A wallet made from a generated mnemonic, since this project keeps no phrase: every expectation is made from the wallet's own keys.
    private static readonly HdWallet TestWallet = HdWallet.FromMnemonic(Mnemonic.Generate(), NetworkType.Preprod);

    [Theory]
    [InlineData("send", false)]
    [InlineData("other-delegation", false)]
    [InlineData("vote", false)]
    [InlineData("delegation", true)]
    [InlineData("withdrawal", true)]
    [InlineData("required-signer", true)]
    public void Sign_AddsTheStakeWitnessOnlyWhereTheBodyNamesTheStakeKey(string part, bool stakeWitness)
    {
        Transaction tx = Read(BodyOf(part));

        Transaction expected = stakeWitness ? tx.Sign(TestWallet.PaymentKey, TestWallet.StakeKey) : tx.Sign(TestWallet.PaymentKey);

        Assert.Equal(expected.ToCbor(), tx.Sign(TestWallet).ToCbor());
        Assert.NotEqual(tx.ToCbor(), tx.Sign(TestWallet).ToCbor());
    }

    // The two cases differ in their bytes, so the theory above tells a payment witness alone from both.
    [Fact]
    public void Sign_ThePaymentWitnessAloneAndBothWitnessesAreDifferentBytes()
    {
        Transaction tx = Read(BodyOf("send"));

        Assert.NotEqual(tx.Sign(TestWallet.PaymentKey).ToCbor(), tx.Sign(TestWallet.PaymentKey, TestWallet.StakeKey).ToCbor());
    }

    // A send built by From from the wallet's address is signed by the payment key alone, and nothing is left to sign.
    [Fact]
    public async Task Sign_ASendFromTheWalletsAddress_LeavesNoSignerMissing()
    {
        ResolvedInput funds = new(TransactionInput.Create(new TxId([1, .. new byte[31]]), 0),
            PostAlonzoTransactionOutput.Create(AddressBytes.Create(TestWallet.Address.ToBytes()), Lovelace.Create(30_000_000)));
        CliSnapshotProvider provider = new(fixture.Pp(fixture.Row("F01")), [funds]);
        Transaction completed = await new TxBuilder(provider).From(TestWallet.Address)
            .PayLovelace(WalletAddress.FromBytes(PayeeAddress).ToBech32(), 2_000_000).CompleteAsync(TestContext.Current.CancellationToken);
        ResolvedInput[] utxos = [funds];

        Transaction signed = completed.Sign(TestWallet);

        Assert.NotEmpty(completed.MissingSigners(utxos));
        Assert.Empty(signed.MissingSigners(utxos));
        Assert.Equal(completed.Sign(TestWallet.PaymentKey).ToCbor(), signed.ToCbor());
    }

    private static string StakeKeyHash => Convert.ToHexString(HashUtil.Blake2b224(TestWallet.StakeKey.GetPublicKey().Key.Span));

    // The body {0: [input], 1: [], 2: 0} with the field the part names: a delegation of the stake key or of another credential, a withdrawal from the reward address, a required signer, or a vote of the stake key hash.
    private static string BodyOf(string part) => part switch
    {
        "send" => "A3" + "00" + "81" + Input + "0180" + "0200",
        "delegation" => "A4" + "00" + "81" + Input + "0180" + "0200" + "04" + "81" + Delegation(StakeKeyHash),
        "other-delegation" => "A4" + "00" + "81" + Input + "0180" + "0200" + "04" + "81" + Delegation(OtherHash),
        "withdrawal" => "A4" + "00" + "81" + Input + "0180" + "0200" + "05" + "A1" + "581D" + Convert.ToHexString(TestWallet.StakeAddress.ToBytes()) + "01",
        "required-signer" => "A4" + "00" + "81" + Input + "0180" + "0200" + "0E" + "81" + "581C" + StakeKeyHash,
        "vote" => "A4" + "00" + "81" + Input + "0180" + "0200" + "13" + "A1" + Vote("02", StakeKeyHash),
        _ => throw new ArgumentOutOfRangeException(nameof(part)),
    };

    // The stake delegation [2, [0, key hash], pool hash].
    private static string Delegation(string keyHash) => "83" + "02" + "82" + "00" + "581C" + keyHash + "581C" + OtherHash;

    // A voter [tag, key hash] and its vote yes, without an anchor, on the governance action [ActionId, 0].
    private static string Vote(string tag, string voter) => "82" + tag + "581C" + voter + "A1" + "82" + "5820" + ActionId + "00" + "82" + "01" + "F6";

    // A Conway envelope [body, witnesses, true, null] with no witnesses, read as a Conway transaction.
    private static Transaction Read(string body) => Transaction.Read(Convert.FromHexString("84" + body + "A0" + "F5F6"), Era.Conway);
}
