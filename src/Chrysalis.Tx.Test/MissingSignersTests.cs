using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Wallet.Models.Keys;
using Chrysalis.Wallet.Utils;
using Xunit;

namespace Chrysalis.Tx.Test;

/// <summary>The key hashes a transaction still needs, over transactions read from bytes whose keys are made from repeated bytes.</summary>
public sealed class MissingSignersTests
{
    private static readonly string SpentTxId = string.Concat(Enumerable.Repeat("ab", 32));
    private static readonly string OtherTxId = string.Concat(Enumerable.Repeat("cd", 32));

    // The transaction input [SpentTxId, 0].
    private static readonly string Input = "825820" + SpentTxId + "00";

    [Fact]
    public void ADelegationsStakeKeyAndAnUnsignedInputsPaymentKeyAreListedUntilBothHaveSigned()
    {
        PrivateKey paymentKey = Key(1);
        PrivateKey stakeKey = Key(2);
        KeyHash payment = HashOf(paymentKey);
        KeyHash stake = HashOf(stakeKey);

        // Body {0: [input], 1: [], 2: 0, 4: [stake delegation [2, [0, stake key hash], pool hash]]}.
        string pool = string.Concat(Enumerable.Repeat("09", 28));
        string certificate = "83" + "02" + "82" + "00" + "581C" + stake.ToString() + "581C" + pool;
        Transaction tx = Read("A4" + "00" + "81" + Input + "0180" + "0200" + "04" + "81" + certificate, "A0");
        ResolvedInput[] utxos = [Spent([0x60, .. payment.ToArray()])];

        Assert.Equal(Sorted([payment, stake]), Sorted(tx.MissingSigners(utxos)));
        Assert.Equal(Sorted([stake]), Sorted(tx.Sign(paymentKey).MissingSigners(utxos)));
        Assert.Equal(Sorted([payment]), Sorted(tx.Sign(stakeKey).MissingSigners(utxos)));
        Assert.Empty(tx.Sign(paymentKey, stakeKey).MissingSigners(utxos));
    }

    [Fact]
    public void AOneOfTwoAnyScriptWithOneKeySignedAddsNothing()
    {
        PrivateKey firstKey = Key(3);
        PrivateKey secondKey = Key(4);
        KeyHash first = HashOf(firstKey);
        KeyHash second = HashOf(secondKey);

        // The native script any [sig first, sig second] is [2, [[0, first], [0, second]]]; its hash is the Blake2b-224 of 00 and its bytes.
        string script = "82" + "02" + "82" + "82" + "00" + "581C" + first.ToString() + "82" + "00" + "581C" + second.ToString();
        byte[] preimage = [0x00, .. Convert.FromHexString(script)];
        byte[] scriptHash = HashUtil.Blake2b224(preimage);

        // The input sits at the script's enterprise address; the script is in the witness set (key 1).
        Transaction tx = Read("A3" + "00" + "81" + Input + "0180" + "0200", "A1" + "01" + "81" + script);
        ResolvedInput[] utxos = [Spent([0x70, .. scriptHash])];

        Assert.Equal(Sorted([first, second]), Sorted(tx.MissingSigners(utxos)));
        Assert.Empty(tx.Sign(firstKey).MissingSigners(utxos));
        Assert.Empty(tx.Sign(secondKey).MissingSigners(utxos));
    }

    [Fact]
    public void AMissingReferenceInputThrowsAnArgumentExceptionNamingIt()
    {
        KeyHash payment = HashOf(Key(5));

        // Body {0: [input], 1: [], 2: 0, 18: [[OtherTxId, 7]]}; the reference input is not among the resolved UTxOs.
        Transaction tx = Read("A4" + "00" + "81" + Input + "0180" + "0200" + "12" + "81" + "825820" + OtherTxId + "07", "A0");
        ResolvedInput[] utxos = [Spent([0x60, .. payment.ToArray()])];

        ArgumentException error = Assert.Throws<ArgumentException>(() => tx.MissingSigners(utxos));
        Assert.Contains(OtherTxId, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("7", error.Message, StringComparison.Ordinal);
        Assert.Equal("utxos", error.ParamName);
    }

    // A key made from one repeated byte.
    private static PrivateKey Key(byte seed) => new([.. Enumerable.Repeat(seed, 32)], new byte[32]);

    private static KeyHash HashOf(PrivateKey key) => new(HashUtil.Blake2b224(VKeyWitness.Create(key.GetPublicKey().Key, new byte[64]).VKey.Span));

    // A Conway envelope [body, witnesses, true, null] read as a Conway transaction.
    private static Transaction Read(string body, string witnesses) => Transaction.Read(Convert.FromHexString("84" + body + witnesses + "F5F6"), Era.Conway);

    // The UTxO [SpentTxId, 0] of 5 ada at the given address.
    private static ResolvedInput Spent(byte[] address) => new(TransactionInput.Create(new TxId(Convert.FromHexString(SpentTxId)), 0),
        PostAlonzoTransactionOutput.Create(Address.Create(address), Lovelace.FromAmount(5_000_000)));

    private static string[] Sorted(IEnumerable<KeyHash> keys) => [.. keys.Select(key => key.ToString()).Order(StringComparer.Ordinal)];
}
