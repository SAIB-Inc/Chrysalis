using Blake2Fast;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Test;

/// <summary>Each member of Transaction on each of its five cases, and the body members that return CborMap or a read-only dictionary.</summary>
public sealed class TransactionMemberTests
{
    // The body {0: [], 1: [], 2: 0}; the Dijkstra reader is given its inputs as an empty tag-258 set, as the ledger golden has them.
    private const string EarlyBody = "A3008001800200";
    private const string DijkstraBody = "A300D901028001800200";

    private const string PolicyHex = "22222222222222222222222222222222222222222222222222222222";
    private const string VoterHex = "33333333333333333333333333333333333333333333333333333333";
    private const string ActionHex = "4444444444444444444444444444444444444444444444444444444444444444";
    private const string KeyGuardHex = "55555555555555555555555555555555555555555555555555555555";
    private const string ScriptGuardHex = "66666666666666666666666666666666666666666666666666666666";

    [Theory]
    [InlineData("PostMaryTransaction", Era.Conway, "84" + EarlyBody + "A0F5F6", EarlyBody, null)]
    [InlineData("PostMaryTransaction", Era.Conway, "84" + EarlyBody + "A0F5A0", EarlyBody, "A0")]
    [InlineData("AllegraTransaction", Era.Mary, "83" + EarlyBody + "A0F6", EarlyBody, null)]
    [InlineData("AllegraTransaction", Era.Mary, "83" + EarlyBody + "A0A0", EarlyBody, "A0")]
    [InlineData("ShelleyTransaction", Era.Shelley, "83" + EarlyBody + "A0F6", EarlyBody, null)]
    [InlineData("ShelleyTransaction", Era.Shelley, "83" + EarlyBody + "A0A0", EarlyBody, "A0")]
    [InlineData("DijkstraTransaction", Era.Dijkstra, "83" + DijkstraBody + "A0F6", DijkstraBody, null)]
    [InlineData("DijkstraTransaction", Era.Dijkstra, "83" + DijkstraBody + "A0A0", DijkstraBody, "A0")]
    [InlineData("DijkstraLegacyTransaction", Era.Dijkstra, "84" + DijkstraBody + "A0F5F6", DijkstraBody, null)]
    [InlineData("DijkstraLegacyTransaction", Era.Dijkstra, "84" + DijkstraBody + "A0F5A0", DijkstraBody, "A0")]
    public void EachMemberReadsTheCaseItHolds(string caseName, Era era, string hex, string bodyHex, string? auxiliaryHex)
    {
        byte[] bytes = Convert.FromHexString(hex);
        Transaction tx = Transaction.Read(bytes, era);
        Assert.Equal(caseName, tx.Value!.GetType().Name);
        Assert.Equal(bodyHex, Convert.ToHexString(tx.Body.Raw.Span));
        Assert.Equal("A0", Convert.ToHexString(tx.Witnesses.Raw.Span));
        Assert.Equal(era == Era.Dijkstra, tx.Body.Value is DijkstraTransactionBody);
        Assert.Equal(era == Era.Dijkstra, tx.Witnesses.Value is DijkstraTransactionWitnessSet);
        Assert.Equal(auxiliaryHex, tx.AuxiliaryData is { } auxiliary ? Convert.ToHexString(auxiliary.Raw.Span) : null);
        Assert.Equal(bytes.Length, tx.Size);
        Assert.Equal(tx.Body.Hash, tx.Id);
        Assert.Equal(Convert.ToHexStringLower(Blake2b.HashData(32, Convert.FromHexString(bodyHex))), tx.Id.ToString());
        Assert.Equal(hex, Convert.ToHexString(tx.ToCbor()));
        Assert.Equal(Convert.ToHexStringLower(bytes), tx.ToCborHex());
    }

    [Fact]
    public void MintAndWithdrawalsAreCborMaps()
    {
        TransactionBody body = ConwayBody().Body;

        // The reward account E0 11..11 withdraws 7; the policy 22..22 mints 5 of the asset AA and burns 3 of the asset BB.
        CborMap<RewardAccount, ulong>? withdrawals = body.Withdrawals;
        Assert.True(withdrawals.HasValue);
        KeyValuePair<RewardAccount, ulong> withdrawal = Assert.Single(withdrawals!.Value);
        Assert.Equal("E0" + string.Concat(Enumerable.Repeat("11", 28)), Convert.ToHexString(withdrawal.Key.Value.Span));
        Assert.Equal(7UL, withdrawal.Value);

        CborMap<PolicyId, TokenBundleMint>? mint = body.Mint;
        Assert.True(mint.HasValue);
        KeyValuePair<PolicyId, TokenBundleMint> policy = Assert.Single(mint!.Value);
        Assert.Equal(PolicyId.Parse(PolicyHex), policy.Key);
        Assert.True(mint.Value.ContainsKey(PolicyId.Parse(PolicyHex)));
        (string Name, long Quantity)[] assets = [.. policy.Value.Value.Select(static asset => (Convert.ToHexString(asset.Key.Span), asset.Value))];
        Assert.Equal([("AA", 5L), ("BB", -3L)], assets);
        Dictionary<string, long> byName = policy.Value.ToDictionary();
        Assert.Equal(2, byName.Count);
        Assert.Equal(5L, byName["AA"]);
        Assert.Equal(-3L, byName["BB"]);
    }

    [Fact]
    public void GetVotingProceduresReturnsTheEntriesOfTheBody()
    {
        TransactionBody body = ConwayBody().Body;

        IReadOnlyDictionary<Voter, GovActionIdVotingProcedure>? votes = body.GetVotingProcedures();
        Assert.NotNull(votes);
        KeyValuePair<Voter, GovActionIdVotingProcedure> vote = Assert.Single(votes);
        Assert.Equal(2, vote.Key.Tag);
        Assert.Equal(VoterHex, vote.Key.Hash.ToString());
        KeyValuePair<GovActionId, VotingProcedure> procedure = Assert.Single(vote.Value.Value);
        Assert.Equal(ActionHex, procedure.Key.TransactionId.ToString());
        Assert.Equal(0UL, procedure.Key.GovActionIndex);
        Assert.Equal(1, procedure.Value.Vote);
        Assert.Null(procedure.Value.Anchor);

        Transaction early = Transaction.Read(Convert.FromHexString("84" + EarlyBody + "A0F5F6"), Era.Conway);
        Assert.Null(early.Body.GetVotingProcedures());
    }

    [Fact]
    public void GetRequiredTopLevelGuardsReturnsTheEntriesOfADijkstraBody()
    {
        // Key 24: a key-hash guard with no datum (nil) and a script-hash guard with the datum 1.
        string guards = "1818A2" + "82" + "00" + "581C" + KeyGuardHex + "F6" + "82" + "01" + "581C" + ScriptGuardHex + "01";
        string dijkstraBody = "A400D9010280" + "0180" + "0200" + guards;
        TransactionBody body = Transaction.Read(Convert.FromHexString("83" + dijkstraBody + "A0F6"), Era.Dijkstra).Body;

        IReadOnlyDictionary<Credential, RequiredGuardDatum>? required = body.GetRequiredTopLevelGuards();
        Assert.NotNull(required);
        (int Type, string Hash, bool HasDatum)[] entries = [.. required.Select(static entry => (entry.Key.Type, entry.Key.Hash.ToString(), entry.Value.Datum is not null)).OrderBy(static entry => entry.Type)];
        Assert.Equal([(0, KeyGuardHex, false), (1, ScriptGuardHex, true)], entries);

        Assert.Null(ConwayBody().Body.GetRequiredTopLevelGuards());
    }

    // A Conway transaction whose body has a withdrawal (key 5), a mint (key 9) and a vote (key 19).
    private static Transaction ConwayBody()
    {
        string withdrawal = "05A1" + "581DE0" + string.Concat(Enumerable.Repeat("11", 28)) + "07";
        string mint = "09A1" + "581C" + PolicyHex + "A2" + "41AA05" + "41BB22";
        string vote = "13A1" + "82" + "02" + "581C" + VoterHex + "A1" + "82" + "5820" + ActionHex + "00" + "82" + "01" + "F6";
        return Transaction.Read(Convert.FromHexString("84" + "A6008001800200" + withdrawal + mint + vote + "A0F5F6"), Era.Conway);
    }
}
