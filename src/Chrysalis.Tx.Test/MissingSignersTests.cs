using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Wallet.Models.Keys;
using Chrysalis.Wallet.Utils;
using Xunit;

namespace Chrysalis.Tx.Test;

/// <summary>The key hashes a transaction still needs, over transactions read from bytes whose keys are made from repeated bytes.</summary>
public sealed class MissingSignersTests
{
    private const string ByteString28 = "581C" + "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string ByteString32 = "5820" + "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

    private static readonly string SpentTxId = string.Concat(Enumerable.Repeat("ab", 32));
    private static readonly string OtherTxId = string.Concat(Enumerable.Repeat("cd", 32));
    private static readonly string ActionId = string.Concat(Enumerable.Repeat("EF", 32));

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

    // Lists inside each other, all, any and 1-of-1 in turn, around one key that has not signed: the bytes by hand from the ledger's native_script, the hash by b2sum -l 224 over 00 and those bytes.
    // The last row fills a transaction of nearly the 16,384 bytes the network takes.
    [Theory]
    [InlineData(64, "a39e5e27d8052cc23339cf46f7dc41a19e12ab624caa8d741ef06d83")]
    [InlineData(65, "2e4e271d91a4799de118994cf48b226e3544d53634f2f2b7b9f64947")]
    [InlineData(4_800, "1f6441d793d211de606d69a56fb6cc71fc855d472f52c2ef0cb4dfed")]
    public void ANativeScriptOfMoreThan64ListsInsideEachOtherIsRefused(int lists, string hash)
    {
        string script = string.Concat(Enumerable.Range(0, lists).Select(level => (level % 3) switch { 0 => "820181", 1 => "820281", _ => "83030181" })) + "8200" + ByteString28;
        Transaction tx = Read("A3" + "00" + "81" + Input + "0180" + "0200", "A1" + "01" + "81" + script);
        ResolvedInput spent = Spent([0x70, .. Convert.FromHexString(hash)]);
        TransactionBuilder builder = new TransactionBuilder().AddInput(spent.Outref).AddNativeScript(NativeScript.Read(Convert.FromHexString(script)));

        Func<IEnumerable<KeyHash>>[] walks = [() => tx.MissingSigners([spent]), () => WitnessRequirements.FromBuilder(builder, [spent]).VKeyHashes];
        foreach (Func<IEnumerable<KeyHash>> walk in walks)
        {
            if (lists <= 64)
            {
                Assert.Equal(new string('a', 56), Assert.Single(walk()).ToString());
            }
            else
            {
                NotSupportedException error = Assert.Throws<NotSupportedException>(() => _ = walk());
                Assert.Equal($"Native script {hash} holds more than 64 lists inside each other.", error.Message);
            }
        }

        // A script that the transaction carries and does not need is not looked at.
        Assert.Equal(new string('b', 56), Assert.Single(tx.MissingSigners([Spent([0x60, .. Enumerable.Repeat((byte)0xBB, 28)])])).ToString());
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

    // Body {0: #6.258([input]), 1: [], 2: 0, 14: guards}: in the Dijkstra form key 14 holds key hashes or credentials (dijkstra.cddl:651),
    // and a guard that is a key must sign (cardano-ledger 48bf9494a9, Dijkstra/TxBody.hs:1423-1427). The rows are a key hash and a key credential.
    [Theory]
    [InlineData("D9010281" + ByteString28)]
    [InlineData("D90102818200" + ByteString28)]
    public void AKeyThatGuardsADijkstraTransactionIsListed(string guards)
    {
        PrivateKey paymentKey = Key(7);
        KeyHash payment = HashOf(paymentKey);
        KeyHash guard = KeyHash.Parse(ByteString28[4..]);
        Transaction tx = Transaction.Read(Convert.FromHexString("83" + "A4" + "00" + "D9010281" + Input + "0180" + "0200" + "0E" + guards + "A0F6"), Era.Dijkstra);
        ResolvedInput[] utxos = [Spent([0x60, .. payment.ToArray()])];

        Assert.Equal(Sorted([payment, guard]), Sorted(tx.MissingSigners(utxos)));
        Assert.Equal(Sorted([guard]), Sorted(tx.Sign(paymentKey).MissingSigners(utxos)));
    }

    // Body {0: #6.258([input]), 1: [], 2: 0, 4: #6.258([certificate])}: a pool registration of eleven elements, its BLS key nil, with pledge 0, cost 0, margin 1/100,
    // a reward account of zeros and one owner. As for one of ten elements, the operator and each owner must sign.
    [Fact]
    public void APoolRegistrationWithABlsKeyListsItsOperatorAndItsOwner()
    {
        PrivateKey paymentKey = Key(8);
        PrivateKey operatorKey = Key(9);
        PrivateKey ownerKey = Key(17);
        KeyHash payment = HashOf(paymentKey);
        KeyHash poolOperator = HashOf(operatorKey);
        KeyHash owner = HashOf(ownerKey);
        string certificate = "8B" + "03" + "581C" + poolOperator.ToString() + ByteString32 + "F6" + "00" + "00" + "D81E" + "82" + "01" + "1864"
            + "581D" + "E0" + new string('0', 56) + "81" + "581C" + owner.ToString() + "80" + "F6";
        Transaction tx = Transaction.Read(Convert.FromHexString("83" + "A4" + "00" + "D9010281" + Input + "0180" + "0200" + "04" + "D9010281" + certificate + "A0F6"), Era.Dijkstra);
        ResolvedInput[] utxos = [Spent([0x60, .. payment.ToArray()])];

        Assert.Equal(Sorted([payment, poolOperator, owner]), Sorted(tx.MissingSigners(utxos)));
        Assert.Empty(tx.Sign(paymentKey, operatorKey, ownerKey).MissingSigners(utxos));
    }

    // Body {0: #6.258([input]), 1: [output], 2: 0, 9: {policy: {h'': 1}}}, the witness set empty; in the second row the output is the collateral return, key 16, and list 1 is empty.
    // The output {0: address, 1: 5 ada, 3: #6.24(h'8200' and the script)} holds the policy's native script [0, key hash] as its reference script; in the Dijkstra form that copy
    // counts as provided (cardano-ledger 48bf9494a9, Dijkstra/UTxO.hs:227-236), so its key must sign.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMintPolicyThatOnlyTheTransactionsOwnOutputHoldsListsItsKey(bool onTheReturn)
    {
        PrivateKey paymentKey = Key(18);
        PrivateKey policyKey = Key(19);
        KeyHash payment = HashOf(paymentKey);
        KeyHash signer = HashOf(policyKey);
        string script = "82" + "00" + "581C" + signer.ToString();
        byte[] preimage = [0x00, .. Convert.FromHexString(script)];
        string policy = Convert.ToHexString(HashUtil.Blake2b224(preimage));
        string output = "A3" + "00" + "581D60" + payment.ToString() + "01" + "1A004C4B40" + "03" + "D818" + "5822" + "8200" + script;
        string body = (onTheReturn ? "A5" : "A4") + "00" + "D9010281" + Input + (onTheReturn ? "0180" : "0181" + output) + "0200" + "09" + "A1" + "581C" + policy + "A1" + "40" + "01" + (onTheReturn ? "10" + output : "");
        Transaction tx = Transaction.Read(Convert.FromHexString("83" + body + "A0F6"), Era.Dijkstra);
        ResolvedInput[] utxos = [Spent([0x60, .. payment.ToArray()])];

        Assert.Equal(Sorted([payment, signer]), Sorted(tx.MissingSigners(utxos)));
        Assert.Empty(tx.Sign(paymentKey, policyKey).MissingSigners(utxos));
    }

    // A script guard [1, hash] needs its script run, and sub-transactions their own keys: the walk covers neither.
    [Fact]
    public void ADijkstraTransactionWithAScriptGuardIsRefused()
    {
        Transaction tx = Transaction.Read(Convert.FromHexString("83" + "A4" + "00" + "D9010280" + "0180" + "0200" + "0E" + "D90102818201" + ByteString28 + "A0F6"), Era.Dijkstra);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => tx.MissingSigners([]));
        Assert.Equal("The keys of sub-transactions and of script guards are not walked.", error.Message);
    }

    // Body {0: #6.258([]), 1: [], 2: 0, 23: [[{0: #6.258([]), 1: []}, {}, null]]}: one sub-transaction, with no inputs or outputs.
    [Fact]
    public void ADijkstraTransactionWithASubTransactionIsRefused()
    {
        Transaction tx = Transaction.Read(Convert.FromHexString("83" + "A4" + "00" + "D9010280" + "0180" + "0200" + "17" + "81" + "83" + "A2" + "00" + "D9010280" + "0180" + "A0" + "F6" + "A0F6"), Era.Dijkstra);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => tx.MissingSigners([]));
        Assert.Equal("The keys of sub-transactions and of script guards are not walked.", error.Message);
    }

    // The first row is a genesis key delegation [5, genesis hash, delegate hash, VRF hash], the second a move of instantaneous rewards [6, [0, 5000000]].
    [Theory]
    [InlineData("8405" + ByteString28 + ByteString28 + ByteString32)]
    [InlineData("820682001A004C4B40")]
    public void AGenesisKeyDelegationOrAMoveOfInstantaneousRewardsIsRefused(string certificate)
    {
        KeyHash payment = HashOf(Key(6));

        // Body {0: [input], 1: [], 2: 0, 4: [certificate]}.
        Transaction tx = Read("A4" + "00" + "81" + Input + "0180" + "0200" + "04" + "81" + certificate, "A0");
        ResolvedInput[] utxos = [Spent([0x60, .. payment.ToArray()])];

        NotSupportedException error = Assert.Throws<NotSupportedException>(() => tx.MissingSigners(utxos));
        Assert.Equal("Pre-Conway certificate is not supported.", error.Message);
    }

    [Fact]
    public void AnInputAtAByronAddressThrowsAnArgumentException()
    {
        // The Byron address [#6.24(h'83 581C root A0 00'), 0]: a root of 28 bytes, no attributes, type 0.
        byte[] byron = Convert.FromHexString("82D8185821" + "83" + "581C" + string.Concat(Enumerable.Repeat("EE", 28)) + "A0" + "00" + "1A00000000");
        Transaction tx = Read("A3" + "00" + "81" + Input + "0180" + "0200", "A0");
        ResolvedInput[] utxos = [Spent(byron)];

        ArgumentException error = Assert.Throws<ArgumentException>(() => tx.MissingSigners(utxos));
        Assert.Contains("Byron", error.Message, StringComparison.Ordinal);
        Assert.Equal("self", error.ParamName);
    }

    // A transaction in which seven different keys each have a role, in this order: the spent input's payment key, the collateral input's, the withdrawing account's, the committee member's vote, the DRep's vote,
    // the pool's vote and the required signer. The mask says which keys have signed, bit 0 the first; the keys listed are exactly the others.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    [InlineData(127)]
    public void EachKeyATransactionNamesIsListedUntilItHasSigned(int signedMask)
    {
        PrivateKey[] keys = [Key(10), Key(11), Key(12), Key(13), Key(14), Key(15), Key(16)];
        KeyHash[] hashes = [.. keys.Select(HashOf)];

        // Body {0: [input], 1: [], 2: 0, 5: {reward account: 1}, 13: [collateral input], 14: [required signer], 19: {committee vote, DRep vote, pool vote}}.
        string body = "A7" + "00" + "81" + Input + "0180" + "0200"
            + "05" + "A1" + "581DE0" + hashes[2].ToString() + "01"
            + "0D" + "81" + "825820" + SpentTxId + "01"
            + "0E" + "81" + "581C" + hashes[6].ToString()
            + "13" + "A3" + Vote("00", hashes[3]) + Vote("02", hashes[4]) + Vote("04", hashes[5]);
        Transaction tx = Read(body, "A0");
        ResolvedInput[] utxos = [Spent([0x60, .. hashes[0].ToArray()]), Spent([0x60, .. hashes[1].ToArray()], 1)];

        PrivateKey[] signers = [.. keys.Where((_, role) => ((signedMask >> role) & 1) != 0)];
        KeyHash[] unsigned = [.. hashes.Where((_, role) => ((signedMask >> role) & 1) == 0)];

        Assert.Equal(Sorted(unsigned), Sorted(tx.Sign(signers).MissingSigners(utxos)));
    }

    // A key made from one repeated byte.
    private static PrivateKey Key(byte seed) => new([.. Enumerable.Repeat(seed, 32)], new byte[32]);

    private static KeyHash HashOf(PrivateKey key) => new(HashUtil.Blake2b224(VKeyWitness.Create(key.GetPublicKey().Key, new byte[64]).VKey.Span));

    // A Conway envelope [body, witnesses, true, null] read as a Conway transaction.
    private static Transaction Read(string body, string witnesses) => Transaction.Read(Convert.FromHexString("84" + body + witnesses + "F5F6"), Era.Conway);

    // The UTxO [SpentTxId, index] of 5 ada at the given address.
    private static ResolvedInput Spent(byte[] address, ulong index = 0) => new(TransactionInput.Create(new TxId(Convert.FromHexString(SpentTxId)), index),
        PostAlonzoTransactionOutput.Create(AddressBytes.Create(address), Lovelace.Create(5_000_000)));

    // A voter [tag, key hash] and its vote yes, without an anchor, on the governance action [ActionId, 0].
    private static string Vote(string tag, KeyHash voter) => "82" + tag + "581C" + voter.ToString() + "A1" + "82" + "5820" + ActionId + "00" + "82" + "01" + "F6";

    private static string[] Sorted(IEnumerable<KeyHash> keys) => [.. keys.Select(key => key.ToString()).Order(StringComparer.Ordinal)];
}
