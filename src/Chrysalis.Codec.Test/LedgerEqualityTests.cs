using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Test;

// The ledger ids and the lazy unions compare by what they hold: equal bytes read from two buffers are equal, hash alike and find each other
// as dictionary keys; an id also across a definite and an indefinite list; a union equals its Detach(); the default value equals only itself.
public class LedgerEqualityTests
{
    private const string Id = "0102030405060708091011121314151617181920212223242526272829303132";
    private const string Hash = "01020304050607080910111213141516171819202122232425262728";
    private const string Body = "A3008001800200";

    private static (T First, T Second) ReadTwice<T>(string hex, Func<ReadOnlyMemory<byte>, T> read) =>
        (read(Convert.FromHexString(hex)), read(Convert.FromHexString(hex)));

    private static TransactionBody BodyOf(ReadOnlyMemory<byte> body) =>
        CborSerializer.Deserialize<PostMaryTransaction>(Convert.FromHexString($"84{Convert.ToHexString(body.Span)}A0F5F6")).Body;

    private static void AssertEqualByValue<T>(T first, T second, T other) where T : notnull
    {
        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.NotEqual(first, other);
        Dictionary<T, int> map = new() { [first] = 1 };
        Assert.True(map.TryGetValue(second, out int found));
        Assert.Equal(1, found);
        Assert.False(map.ContainsKey(other));
        HashSet<T> set = [first, second, other];
        Assert.Equal(2, set.Count);
    }

    [Fact]
    public void TransactionInputsCompareByIdAndIndex()
    {
        (TransactionInput first, TransactionInput second) = ReadTwice($"825820{Id}01", TransactionInput.Read);
        AssertEqualByValue(first, second, TransactionInput.Read(Convert.FromHexString($"825820{Id}02")));
        Assert.True(first == TransactionInput.Read(Convert.FromHexString($"9F5820{Id}01FF")));
        Assert.True(first == TransactionInput.Create(new TxId(Convert.FromHexString(Id)), 1));
    }

    [Fact]
    public void TheOtherLedgerIdsCompareByWhatTheyHold()
    {
        (Credential credential, Credential sameCredential) = ReadTwice($"8200581C{Hash}", Credential.Read);
        AssertEqualByValue(credential, sameCredential, Credential.Read(Convert.FromHexString($"8201581C{Hash}")));
        Assert.True(credential == Credential.Read(Convert.FromHexString($"9F00581C{Hash}FF")));
        (Voter voter, Voter sameVoter) = ReadTwice($"8202581C{Hash}", Voter.Read);
        AssertEqualByValue(voter, sameVoter, Voter.Read(Convert.FromHexString($"8203581C{Hash}")));
        (GovActionId action, GovActionId sameAction) = ReadTwice($"825820{Id}00", GovActionId.Read);
        AssertEqualByValue(action, sameAction, GovActionId.Read(Convert.FromHexString($"825820{Id}01")));
        (RedeemerKey key, RedeemerKey sameKey) = ReadTwice("820001", RedeemerKey.Read);
        AssertEqualByValue(key, sameKey, RedeemerKey.Read(Convert.FromHexString("820101")));
        Assert.True(key == RedeemerKey.Read(Convert.FromHexString("9F0001FF")));
        (RewardAccount account, RewardAccount sameAccount) = ReadTwice($"E1{Hash}", static bytes => new RewardAccount(bytes));
        AssertEqualByValue(account, sameAccount, new RewardAccount(Convert.FromHexString($"E0{Hash}")));
    }

    [Fact]
    public void AUnionComparesByCaseAndBytesAndEqualsItsDetach()
    {
        (TransactionBody first, TransactionBody second) = ReadTwice(Body, BodyOf);
        AssertEqualByValue(first, second, BodyOf(Convert.FromHexString("A3008001800201")));
        TransactionBody detached = first.Detach();
        Assert.True(first == detached);
        Assert.Equal(first.GetHashCode(), detached.GetHashCode());
    }

    [Fact]
    public void TheDefaultValueEqualsOnlyItself()
    {
        Assert.True(default(TransactionInput).Equals(default));
        Assert.False(default(TransactionInput) == TransactionInput.Read(Convert.FromHexString($"825820{Id}00")));
        Assert.Equal(0, default(TransactionInput).GetHashCode());
        Assert.True(default(Credential).Equals(default));
        Assert.False(Credential.Read(Convert.FromHexString($"8200581C{Hash}")) == default);
        Assert.True(default(Voter).Equals(default));
        Assert.True(default(GovActionId).Equals(default));
        Assert.True(default(RedeemerKey).Equals(default));
        Assert.Equal(0, default(RedeemerKey).GetHashCode());
        Assert.True(default(TransactionBody).Equals(default));
        Assert.True(default(TransactionBody) == default(TransactionBody).Detach());
        Assert.False(default(TransactionBody) == BodyOf(Convert.FromHexString(Body)));
    }
}
