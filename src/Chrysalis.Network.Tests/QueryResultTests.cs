using System.Security.Cryptography;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Network.Cbor.Common;
using Chrysalis.Network.Cbor.LocalStateQuery;
using Chrysalis.Network.Core;
using Chrysalis.Network.MiniProtocols;
using Xunit;

namespace Chrysalis.Network.Tests;

// Provenance (Apache-2.0): ouroboros-consensus release-ouroboros-consensus-5.4.0.0 (808e4005),
// ouroboros-consensus-cardano/golden/cardano/QueryVersion3/CardanoNodeToClientVersion19/
// Result_EraMismatchByron, Result_EraMismatchShelley, the Babbage, Conway and Dijkstra GetLedgerTip and GetCurrentPParams queries, and
// Result_Babbage_LedgerTip and Result_Babbage_EmptyPParams;
// release-ouroboros-consensus-6.1.0.0 (ea09ca5b), the same folder: the Conway and Dijkstra GetFilteredDelegationsAndRewardAccounts,
// GetFilteredVoteDelegatees, GetDRepState, GetProposals and GetStakeDistribution2 queries (G); release-ouroboros-consensus-5.5.0.0
// (88ae3dbc), the same folder: Result_Conway_StakeDistribution2, and the request and answer forms in
// ouroboros-consensus-cardano/src/shelley/Ouroboros/Consensus/Shelley/Ledger/Query.hs:742-933;
// cardano-ledger cardano-ledger-conway-1.24.0.2 (8af7a3a9), libs/cardano-ledger-api/golden/conway/ (L): cbor/queryStakePoolDelegsAndRewards,
// queryDRepDelegatees, queryDRepState, queryProposals (committed as Fixtures/LocalStateQuery/query-proposals-conway.cbor) and
// querySetSnapshotStakePoolDistr, with the values of json/ beside them, and golden/dijkstra/cbor/querySetSnapshotStakePoolDistr;
// MsgResult framing from ouroboros-network Codec.hs:112-115.
public sealed class QueryResultTests
{
    internal const string Byron = "828201675368656c6c65798200654279726f6e";
    internal const string Shelley = "828200654279726f6e8201675368656c6c6579";

    public static IEnumerable<object[]> Mismatches()
    {
        string[] helpers = ["tip", "parameters", "address", "input"];
        (string Hex, string Sha256, string QueryEra, string LedgerEra)[] cases =
        [
            (Byron, "db0b7e1431611d06652fa74798465303e2128ffd6090ee78f9fbeb9a7695ff06", "Shelley (1)", "Byron (0)"),
            (Shelley, "bdcc7be632b8438ad6d58f4e3b0cd629da8244b2be6aa896115ee2c007be2c31", "Byron (0)", "Shelley (1)")
        ];
        return from helper in helpers from mismatch in cases select new object[] { helper, mismatch.Hex, mismatch.Sha256, mismatch.QueryEra, mismatch.LedgerEra };
    }

    // Eras 1, 5 and 7 send that era's request but replay the Conway capture as the result: those rows check the request side only.
    [Theory]
    [InlineData("tip", 3, 6, "c1-out-p7-003")]
    [InlineData("tip", 3, 5, "c1-out-p7-003")]
    [InlineData("tip", 3, 1, "c1-out-p7-003")]
    [InlineData("tip", 3, 7, "c1-out-p7-003")]
    [InlineData("era", 5, 6, null)]
    [InlineData("parameters", 7, 6, "c1-out-p7-009")]
    [InlineData("parameters", 7, 5, "c1-out-p7-009")]
    [InlineData("address", 9, 6, "c1-out-p7-012")]
    [InlineData("address", 9, 5, "c1-out-p7-012")]
    [InlineData("address", 9, 7, "c1-out-p7-012")]
    [InlineData("input", 11, 6, "c1-out-p7-015")]
    [InlineData("input", 11, 5, "c1-out-p7-015")]
    [InlineData("input", 11, 7, "c1-out-p7-015")]
    public async Task HelperQueriesInTheLedgerEraAndReturnsTheCapturedResult(string helper, int sequence, int era, string? conwayQuery)
    {
        byte[] reply = PreprodFixtureTests.Wire($"c1-in-p7-{sequence:D3}.cbor");
        using ProtocolReplay replay = Conversation(helper, era, reply);
        await using LocalStateQuery query = new(replay.Channel);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        CborRecord answer = await HelperVersionGuardTests.InvokeHelper(query, helper, deadline.Token);
        Assert.Equal(reply[2..], answer.Raw.ToArray());
        Assert.False(query.IsAcquired);
        // Acquire, the era query as cardano-cli sends it (c4-out-p7-003), the query in the answered era, release.
        List<byte[]> sent = replay.ReadSentPayloads();
        Assert.Equal(conwayQuery is null ? 3 : 4, sent.Count);
        Assert.Equal(PreprodFixtureTests.Wire("c1-out-p7-002.cbor"), sent[0]);
        Assert.Equal(PreprodFixtureTests.Wire("c4-out-p7-003.cbor"), sent[1]);
        if (conwayQuery is not null)
        {
            // G1's Conway query, which the node answered, with the era byte of [3, [0, [0, [era, query]]]] set.
            byte[] expected = PreprodFixtureTests.Wire($"{conwayQuery}.cbor");
            expected[7] = (byte)era;
            Assert.Equal(expected, sent[2]);
        }
        Assert.Equal(PreprodFixtureTests.Wire("c1-out-p7-004.cbor"), sent[^1]);
    }

    // Golden: the block queries [0, [era, query]] of Query_<era>_GetLedgerTip and Query_<era>_GetCurrentPParams,
    // inside the query envelope [0, block query] (ouroboros-consensus 5.4.0.0 Ledger/Query.hs:420-427); and of 6.1.0.0's
    // Query_<era>_GetFilteredDelegationsAndRewardAccounts, _GetFilteredVoteDelegatees, _GetDRepState and _GetProposals, each with an empty set, and _GetStakeDistribution2.
    // The two UTxO rows are Query_Dijkstra_GetUTxOByAddress and Query_Dijkstra_GetUTxOByTxIn of release-ouroboros-consensus-6.1.0.0 (ea09ca5b); their empty set has tag 258,
    // which the ledger's decoder permits and does not ask for (cardano-ledger 48bf9494a9, Decoder.hs:928-930, :1069-1070): ours goes without.
    [Theory]
    [InlineData("tip", 5, "820082058100", "974dfab2a8018adfe9b5eef72f38af9f29148c81cc1cd85f66616eb1bb7085cf")]
    [InlineData("tip", 6, "820082068100", "fd80b9f6d2f00c3a3ee2e9dd125f00b7e9b8a9a1450659a7f2f236d424615ed9")]
    [InlineData("tip", 7, "820082078100", "f06ffdc2c48d2c71b4f6407724c0d7b15297c39099a96881067e5ae4dc63688b")]
    [InlineData("parameters", 5, "820082058103", "db3d61b6341764599c44dd2b3fa5a5eeb715a2725355595052eec428d0c7053b")]
    [InlineData("parameters", 6, "820082068103", "78697eb8345aaeff303bc5ba1af930be40f9f62925b566b87cfea11ab2545409")]
    [InlineData("parameters", 7, "820082078103", "f2c791b7c9ea7a5ef9f6dbb7156dbc2f5e39709e9bd7ba54ade712337b2a3165")]
    [InlineData("address", 7, "820082078206d9010280", "d882efde25c0948508f84c0c900e0de8274e30393fb0cfc506c9675caee0ee00")]
    [InlineData("input", 7, "82008207820fd9010280", "ed5fac05ab808593d72a7e97151ebf4fae1008b4b08148922db611ee9e56841e")]
    [InlineData("accounts", 6, "82008206820ad9010280", "8965f46815641d1e1487890539d857b005818f86d81e0a1e2f4cc221a3504b5e")]
    [InlineData("accounts", 7, "82008207820ad9010280", "c8e0822225e059acae8528a4a69592e38ab1a6c249b0950d9962e18d8bc8721b")]
    [InlineData("vote-delegations", 6, "8200820682181cd9010280", "7bbf81a05d226e3eb1977a7e909da0b27778e8b8f3dfb116ec2e6d0fb30ebb90")]
    [InlineData("vote-delegations", 7, "8200820782181cd9010280", "242672ddfe98a4381fab97050d962782874b40081f22fdb1f6665e31bedc5251")]
    [InlineData("drep-states", 6, "82008206821819d9010280", "cc4064a8a63564226b38b48737d62f5614781e22542ae8ac544d402eaa09601a")]
    [InlineData("drep-states", 7, "82008207821819d9010280", "10ddd1b5cfe5d013c820cd6647df94b83ec0ec7ce8e3325e70c091f4969af40b")]
    [InlineData("proposals", 6, "8200820682181fd9010280", "f75fb4aaf9e5bc87068a4c34f91d5bae901ec3a0120e11f9f3f45e0a1e559695")]
    [InlineData("proposals", 7, "8200820782181fd9010280", "31de12e6d72225b562ed118d6124acd72c3acfb124900827ef000830cdd2ff36")]
    [InlineData("stake-distribution", 6, "82008206811825", "036ceb9fec7326b951cf30005a23d8f1ac259e9a144c352e09e8e9f218db1338")]
    [InlineData("stake-distribution", 7, "82008207811825", "1837ec1543ea3932c41f131a6b400ea38e3015ed8a6ad73d9f23e4bad3afeda3")]
    public void BlockQueryNamesTheGivenEra(string query, int era, string hex, string sha256)
    {
        ArgumentNullException.ThrowIfNull(hex);
        byte[] golden = Convert.FromHexString(hex);
        Assert.Equal(sha256, Convert.ToHexStringLower(SHA256.HashData(golden)));
        QueryReq request = query switch
        {
            "tip" => RawQueries.GetTip((Era)era),
            "address" => RawQueries.GetUtxoByAddress([], (Era)era),
            "input" => RawQueries.GetUtxoByTxIns([], (Era)era),
            "accounts" => RawQueries.GetStakeAccounts([], (Era)era),
            "vote-delegations" => RawQueries.GetVoteDelegations([], (Era)era),
            "drep-states" => RawQueries.GetDRepStates([], (Era)era),
            "proposals" => RawQueries.GetProposals([], (Era)era),
            "stake-distribution" => RawQueries.GetStakeDistribution((Era)era),
            _ => RawQueries.GetCurrentProtocolParams((Era)era)
        };
        byte[] expected = [0x82, 0x00, .. Convert.FromHexString(query is "address" or "input" ? hex.Replace("d90102", "", StringComparison.Ordinal) : hex)];
        Assert.Equal(expected, CborSerializer.Serialize(request));
    }

    // Golden: Result_Babbage_LedgerTip and Result_Babbage_EmptyPParams, read through the helpers.
    [Theory]
    [InlineData("tip", "8182095820376ca6b0aff61f1de5bb12326a5c1b9fed98e886274c1bf05144142d5fb7b3a0", "6685ca9dfcafdc837b735408fc678534d671a00715c9d8c22a0eef7a0ccc9be6")]
    [InlineData("parameters", "8196000000190800000000001864d81e820001d81e820001d81e8200018207000000a082d81e820001d81e82000182000082000000189605", "dd1fb4c34cb5358cd8e51877d34e48f68026d21bbbc738911d0c9f03681f26fe")]
    public async Task HelperReadsABabbageAnswer(string helper, string hex, string sha256)
    {
        byte[] golden = Convert.FromHexString(hex);
        Assert.Equal(sha256, Convert.ToHexStringLower(SHA256.HashData(golden)));
        using ProtocolReplay replay = Conversation(helper, 5, [0x82, 0x04, .. golden]);
        await using LocalStateQuery query = new(replay.Channel);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        CborRecord answer = await HelperVersionGuardTests.InvokeHelper(query, helper, deadline.Token);
        Assert.Equal(golden, answer.Raw.ToArray());
        if (answer is LedgerTipResponse tip)
        {
            Assert.Equal(9UL, Assert.IsType<SpecificPoint>(tip.Point).Slot);
            return;
        }
        ProtocolParams parameters = Assert.IsType<CurrentProtocolParamsResponse>(answer).ProtocolParams;
        Assert.Equal(7UL, parameters.ProtocolVersion?.Major);
        Assert.Equal(2048UL, parameters.MaxTransactionSize);
        Assert.Equal(150UL, parameters.CollateralPercentage);
        Assert.Equal(5UL, parameters.MaxCollateralInputs);
        Assert.Null(parameters.PoolVotingThresholds);
        Assert.Null(parameters.DRepDeposit);
        Assert.Null(parameters.MinFeeRefScriptCostPerByte);
    }

    // The set head d90102 of G's queries; the credentials' bytes and their order, the script first and then the keys by hash, are the map keys
    // of L queryDRepDelegatees, whose first and last are those of L queryDRepState. Only the count byte 84 is SYNTHETIC: G's queries send an
    // empty set, and the live test sends one that is not empty.
    [Theory]
    [InlineData("accounts", "0a")]
    [InlineData("vote-delegations", "181c")]
    [InlineData("drep-states", "1819")]
    public void ArgumentSetsAreWrittenInTheNodesOrder(string query, string tag)
    {
        const string low = "65fc709a5e019b8aba76f6977c1c8770e4b36fa76f434efc588747b7";
        const string middle = "b16b56f5ec064be6ac3cab6035efae86b366cc3dc4a0d571603d70e5";
        List<Credential> given = [Key, Credential.Create(0, Hash28.Parse(middle)), Script, Credential.Create(0, Hash28.Parse(KeyHex)), Credential.Create(0, Hash28.Parse(low))];
        QueryReq request = query switch
        {
            "accounts" => RawQueries.GetStakeAccounts(given, Era.Conway),
            "vote-delegations" => RawQueries.GetVoteDelegations(given, Era.Conway),
            "drep-states" => RawQueries.GetDRepStates(given, Era.Conway),
            _ => throw new ArgumentOutOfRangeException(nameof(query))
        };
        Assert.Equal("82008200820682" + tag + "d9010284" + "8201581c" + ScriptHex + "8200581c" + low + "8200581c" + middle + "8200581c" + KeyHex, Convert.ToHexStringLower(CborSerializer.Serialize(request)));
    }

    // Golden: L queryStakePoolDelegsAndRewards, its second example in the one-item wrapper; the values are those of the JSON beside it.
    [Fact]
    public async Task HelperReadsStakeAccounts()
    {
        byte[] golden = Convert.FromHexString("8282a0a082a28201581ca646474b8f5431261506b6c273d307c7569a4eb6c96b42dd4a29520a581c4cfcdd3101c6b15a71cf3de4bae8c61b5c16fff90099f01e794923388200581ce0a714319812c3f773ba04ec5d6b3ffcd5aad85006805b047b082541581c6d8143487c22dc58eceb5b53f9876e008f052212542d25a0ae8b859ba28201581ca646474b8f5431261506b6c273d307c7569a4eb6c96b42dd4a29520a008200581ce0a714319812c3f773ba04ec5d6b3ffcd5aad85006805b047b0825411a000f4240");
        Assert.Equal("9f00b4c635c6b9dbfbc0cc62e89039c0987ecccf7ab3d5c233ca1bb1dd5efa83", Convert.ToHexStringLower(SHA256.HashData(golden)));
        StakeAccounts accounts = Assert.IsType<StakeAccountsResponse>(await ReadAnswerAsync("accounts", golden[4..])).Accounts;
        Assert.Equal(2, accounts.Delegations.Count);
        Assert.Equal(PoolId.Parse("4cfcdd3101c6b15a71cf3de4bae8c61b5c16fff90099f01e79492338"), accounts.Delegations[Script]);
        Assert.Equal(PoolId.Parse("6d8143487c22dc58eceb5b53f9876e008f052212542d25a0ae8b859b"), accounts.Delegations[Key]);
        Assert.Equal(2, accounts.Rewards.Count);
        Assert.Equal(0UL, accounts.Rewards[Script]);
        Assert.Equal(1_000_000UL, accounts.Rewards[Key]);
    }

    // Golden: L queryDRepDelegatees, its second example in the one-item wrapper: the four kinds of DRep; the values are those of the JSON beside it.
    [Fact]
    public async Task HelperReadsVoteDelegations()
    {
        byte[] golden = Convert.FromHexString("82a0a48201581ca646474b8f5431261506b6c273d307c7569a4eb6c96b42dd4a29520a8201581c4cfcdd3101c6b15a71cf3de4bae8c61b5c16fff90099f01e794923388200581c65fc709a5e019b8aba76f6977c1c8770e4b36fa76f434efc588747b781038200581cb16b56f5ec064be6ac3cab6035efae86b366cc3dc4a0d571603d70e581028200581ce0a714319812c3f773ba04ec5d6b3ffcd5aad85006805b047b0825418200581c6d8143487c22dc58eceb5b53f9876e008f052212542d25a0ae8b859b");
        Assert.Equal("cbe1b0740b35339e4ee48c1bb84d905ca334a00ccd6b9d6b48c49164f404668c", Convert.ToHexStringLower(SHA256.HashData(golden)));
        Dictionary<Credential, DRep> dreps = Assert.IsType<VoteDelegationsResponse>(await ReadAnswerAsync("vote-delegations", golden[2..])).DReps;
        Assert.Equal(4, dreps.Count);
        Assert.True(dreps[Script] is DRepScriptHash script && script.ScriptHash == ScriptHash.Parse("4cfcdd3101c6b15a71cf3de4bae8c61b5c16fff90099f01e79492338"));
        Assert.True(dreps[Key] is DRepAddrKeyHash key && key.KeyHash == KeyHash.Parse("6d8143487c22dc58eceb5b53f9876e008f052212542d25a0ae8b859b"));
        Assert.True(dreps[Credential.Create(0, Hash28.Parse("b16b56f5ec064be6ac3cab6035efae86b366cc3dc4a0d571603d70e5"))] is Abstain);
        Assert.True(dreps[Credential.Create(0, Hash28.Parse("65fc709a5e019b8aba76f6977c1c8770e4b36fa76f434efc588747b7"))] is DRepNoConfidence);
    }

    // Golden: L queryDRepState, its second example in the one-item wrapper; the values are those of the JSON beside it. Neither state has
    // a delegator, so the SYNTHETIC row (from cardano-ledger libs/cardano-ledger-core/src/Cardano/Ledger/DRep.hs:192-199) makes the last
    // byte, the key DRep's empty set 80, a set of one, 81, holding the script credential of the same golden.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HelperReadsDRepStates(bool delegator)
    {
        byte[] golden = Convert.FromHexString("82a0a28201581ca646474b8f5431261506b6c273d307c7569a4eb6c96b42dd4a29520a84008000d90102808200581ce0a714319812c3f773ba04ec5d6b3ffcd5aad85006805b047b08254184186481827368747470733a2f2f6578616d706c652e636f6d582003170a2e7597b7b7e3d84c05391d139a62b157e78786d8c082f29dcf4c1113141a1dcd6500d9010280");
        Assert.Equal("7bc1fddeffa926246b5fc960dee5f1e813ec28e0ab468ecf47ea8b6d1dc0c414", Convert.ToHexStringLower(SHA256.HashData(golden)));
        byte[] value = delegator ? [.. golden[2..^1], 0x81, .. Convert.FromHexString("8201581c" + ScriptHex)] : golden[2..];
        Dictionary<Credential, DRepState> states = Assert.IsType<DRepStatesResponse>(await ReadAnswerAsync("drep-states", value)).States;
        Assert.Equal(2, states.Count);
        DRepState script = states[Script];
        Assert.Equal((0UL, 0, 0UL), (script.ExpiryEpoch, script.Anchor.Count, script.Deposit));
        Assert.Empty(script.Delegators);
        DRepState key = states[Key];
        Assert.Equal((100UL, 500_000_000UL), (key.ExpiryEpoch, key.Deposit));
        Anchor anchor = Assert.Single(key.Anchor);
        Assert.Equal("https://example.com", anchor.Url);
        Assert.Equal(Hash32.Parse("03170a2e7597b7b7e3d84c05391d139a62b157e78786d8c082f29dcf4c111314"), anchor.ContentHash);
        Credential[] delegators = delegator ? [Script] : [];
        Assert.Equal(delegators, key.Delegators);
    }

    // The id of L queryProposals' first proposal, given twice, is named once; only the count byte 81 is SYNTHETIC.
    [Fact]
    public void AnActionIdGivenTwiceIsWrittenOnce()
    {
        const string id = "825820ee155ace9c40292074cb6aff8c9ccdd273c81648ff1149ef36bcea6ebb8a3e2500";
        GovActionId given = CborSerializer.Deserialize<GovActionId>(Convert.FromHexString(id));
        QueryReq request = RawQueries.GetProposals([given, GovActionId.Create(TxId.Parse("ee155ace9c40292074cb6aff8c9ccdd273c81648ff1149ef36bcea6ebb8a3e25"), 0)], Era.Conway);
        Assert.Equal("82008200820682181fd9010281" + id, Convert.ToHexStringLower(CborSerializer.Serialize(request)));
    }

    // Golden: L queryProposals, committed as Fixtures/LocalStateQuery/query-proposals-conway.cbor; its second example in the one-item
    // wrapper: seven proposals. The values are those of json/queryProposals.json: the second proposal has a committee yes, a DRep no and
    // a pool abstain, proposed in epoch 50 and expiring after 80.
    [Fact]
    public async Task HelperReadsProposals()
    {
        byte[] golden = PreprodFixtures.Read("LocalStateQuery", "query-proposals-conway.cbor");
        Assert.Equal("3146ccf97df2a2d0fb21c9ca51960bba83076784254e87023def3ad616bac1e2", Convert.ToHexStringLower(SHA256.HashData(golden)));
        List<GovActionState> proposals = Assert.IsType<ProposalsResponse>(await ReadAnswerAsync("proposals", golden[2..])).Proposals;
        Assert.Equal(7, proposals.Count);
        GovActionState second = proposals[1];
        Assert.Equal(TxId.Parse("bb30a42c1e62f0afda5f0a4e8a562f7a13a24cea00ee81917b86b89e801314aa"), second.Id.TransactionId);
        Assert.Equal(0UL, second.Id.GovActionIndex);
        Assert.Equal(1, Assert.Single(second.CommitteeVotes, vote => vote.Key == Key).Value);
        Assert.Equal(0, Assert.Single(second.DRepVotes, vote => vote.Key == Credential.Create(0, Hash28.Parse(ScriptHex))).Value);
        Assert.Equal(2, Assert.Single(second.StakePoolVotes, vote => vote.Key == PoolId.Parse("b16b56f5ec064be6ac3cab6035efae86b366cc3dc4a0d571603d70e5")).Value);
        Assert.Equal((50UL, 80UL), (second.ProposedInEpoch, second.ExpiresAfterEpoch));
        Assert.Equal(1_000_000_000UL, second.Proposal.Deposit);
        Assert.True(second.Proposal.GovAction is HardForkInitiationAction);
    }

    // Golden: consensus 5.5.0.0 Result_Conway_StakeDistribution2, in its own one-item wrapper; L querySetSnapshotStakePoolDistr, the third
    // example of the Conway file in the one-item wrapper: shares 3/8 and 1/4, no BLS key; the values are those of the JSON beside it.
    // The mixed map is SYNTHETIC from cardano-ledger libs/cardano-ledger-core/src/Cardano/Ledger/State/PoolDistr.hs:86-98: 82a2, the keyed
    // entry of L's Dijkstra file of that name (229 bytes from offset 81), then the keyless entry and the total of the Conway file (its last
    // 84 bytes). Only that keyed entry has tag 37's layout: the Dijkstra file answers tag 36, which gives every pool four fields
    // (libs/cardano-ledger-api/src/Cardano/Ledger/Api/State/Query.hs:794-802).
    [Fact]
    public async Task HelperReadsTheStakeDistribution()
    {
        byte[] consensus = Convert.FromHexString("8182a1581ce0a714319812c3f773ba04ec5d6b3ffcd5aad85006805b047b08254183d81e820101015820c5e21ab1c9f6022d81c3b25e3436cb7f1df77f9652ae3e1310c28e621dd87b4c01");
        Assert.Equal("02001ad293adc0c020d8a58868f3a6ab29824ff7fff745cd01d0cc7eb3a14786", Convert.ToHexStringLower(SHA256.HashData(consensus)));
        StakeDistribution single = Assert.IsType<StakeDistributionResponse>(await ReadAnswerAsync("stake-distribution", consensus[1..])).Distribution;
        PoolStake only = Assert.Single(single.Pools, pool => pool.Key == PoolId.Parse(KeyHex)).Value;
        Assert.Equal((1UL, 1UL, 1UL, 1UL), (only.Share.Numerator, only.Share.Denominator, only.Stake, single.TotalActiveStake));
        Assert.Null(only.BlsKey);

        byte[] conway = Convert.FromHexString("8382a00182a1581ce0a714319812c3f773ba04ec5d6b3ffcd5aad85006805b047b08254183d81e820101015820c5e21ab1c9f6022d81c3b25e3436cb7f1df77f9652ae3e1310c28e621dd87b4c0182a2581ca646474b8f5431261506b6c273d307c7569a4eb6c96b42dd4a29520a83d81e8203081b000000012a05f2005820c5e21ab1c9f6022d81c3b25e3436cb7f1df77f9652ae3e1310c28e621dd87b4c581ce0a714319812c3f773ba04ec5d6b3ffcd5aad85006805b047b08254183d81e8201041a3b9aca005820c5e21ab1c9f6022d81c3b25e3436cb7f1df77f9652ae3e1310c28e621dd87b4c1b0000000165a0bc00");
        Assert.Equal("08c01856eaaa8a06cf6e1c3e030e4bb57d7a3c70313407dd637c1ba569bbdd7d", Convert.ToHexStringLower(SHA256.HashData(conway)));
        StakeDistribution keyless = Assert.IsType<StakeDistributionResponse>(await ReadAnswerAsync("stake-distribution", conway[78..])).Distribution;
        Assert.Equal(6_000_000_000UL, keyless.TotalActiveStake);
        PoolStake scriptPool = keyless.Pools[PoolId.Parse(ScriptHex)];
        Assert.Equal((3UL, 8UL, 5_000_000_000UL), (scriptPool.Share.Numerator, scriptPool.Share.Denominator, scriptPool.Stake));
        PoolStake keyPool = keyless.Pools[PoolId.Parse(KeyHex)];
        Assert.Equal((1UL, 4UL, 1_000_000_000UL), (keyPool.Share.Numerator, keyPool.Share.Denominator, keyPool.Stake));
        Assert.All(keyless.Pools.Values, pool => Assert.Equal(Hash32.Parse("c5e21ab1c9f6022d81c3b25e3436cb7f1df77f9652ae3e1310c28e621dd87b4c"), pool.VrfKeyHash));
        Assert.All(keyless.Pools.Values, pool => Assert.Null(pool.BlsKey));

        byte[] dijkstra = Convert.FromHexString("8382a00182a1581ce0a714319812c3f773ba04ec5d6b3ffcd5aad85006805b047b08254184d81e820101015820c5e21ab1c9f6022d81c3b25e3436cb7f1df77f9652ae3e1310c28e621dd87b4c800182a2581ca646474b8f5431261506b6c273d307c7569a4eb6c96b42dd4a29520a84d81e8203081b000000012a05f2005820c5e21ab1c9f6022d81c3b25e3436cb7f1df77f9652ae3e1310c28e621dd87b4c81825860a57565542eaa01ef2b910bf0eaba4d98a1e5b8b79cc425db08f8780732d0ea9bc85fc6175f272b2344bb27bc572ebf14022e52689dcedfccf44a00e5bd1aa59db44517217d6b0f21b372169ee761938c28914ddcb9663de54db288e760a8e14f58308114c1b1ef41b6b826f612f6383989ccefc82fb4df4a49dbd828b8fd94db9d0e86a55e22861b585edf411a48374aa42a581ce0a714319812c3f773ba04ec5d6b3ffcd5aad85006805b047b08254184d81e8201041a3b9aca005820c5e21ab1c9f6022d81c3b25e3436cb7f1df77f9652ae3e1310c28e621dd87b4c801b0000000165a0bc00");
        Assert.Equal("6c4d85ad2ad46541322d8e888c4759016701b5bc381a8d0a69add287d250468d", Convert.ToHexStringLower(SHA256.HashData(dijkstra)));
        StakeDistribution mixed = Assert.IsType<StakeDistributionResponse>(await ReadAnswerAsync("stake-distribution", [0x82, 0xa2, .. dijkstra[81..310], .. conway[^84..]])).Distribution;
        Assert.Equal(6_000_000_000UL, mixed.TotalActiveStake);
        CborAny bls = Assert.IsType<CborAny>(mixed.Pools[PoolId.Parse(ScriptHex)].BlsKey);
        Assert.StartsWith("81825860", Convert.ToHexStringLower(bls.Raw.Span), StringComparison.Ordinal);
        BlsKey blsKey = Assert.Single(bls.To<CborList<BlsKey>>());
        Assert.Equal("a57565542eaa01ef2b910bf0eaba4d98a1e5b8b79cc425db08f8780732d0ea9bc85fc6175f272b2344bb27bc572ebf14022e52689dcedfccf44a00e5bd1aa59db44517217d6b0f21b372169ee761938c28914ddcb9663de54db288e760a8e14f", Convert.ToHexStringLower(blsKey.PublicKey.Span));
        Assert.Equal("8114c1b1ef41b6b826f612f6383989ccefc82fb4df4a49dbd828b8fd94db9d0e86a55e22861b585edf411a48374aa42a", Convert.ToHexStringLower(blsKey.PossessionProof.Span));
        Assert.Null(mixed.Pools[PoolId.Parse(KeyHex)].BlsKey);
    }

    [Theory]
    [InlineData("tip", false)]
    [InlineData("tip", true)]
    [InlineData("parameters", true)]
    [InlineData("address", true)]
    [InlineData("input", true)]
    [InlineData("accounts", false)]
    [InlineData("accounts", true)]
    [InlineData("vote-delegations", false)]
    [InlineData("vote-delegations", true)]
    [InlineData("drep-states", false)]
    [InlineData("drep-states", true)]
    [InlineData("proposals", false)]
    [InlineData("proposals", true)]
    [InlineData("stake-distribution", false)]
    [InlineData("stake-distribution", true)]
    public async Task HelperRefusesAnEraItCannotQuery(string helper, bool unknown)
    {
        // The helpers of the queries the node answers only from Conway on refuse Babbage (5) instead of Byron (ouroboros-consensus 5.5.0.0, Query.hs:836).
        bool fromConway = helper is "accounts" or "vote-delegations" or "drep-states" or "proposals" or "stake-distribution";
        ulong era = unknown ? 8UL : fromConway ? (ulong)Era.Babbage : (ulong)Era.Byron; // 8 is the first era after Dijkstra.
        using ProtocolReplay replay = Conversation(helper, (int)era);
        replay.CompleteIncoming();
        await using LocalStateQuery query = new(replay.Channel);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() => HelperVersionGuardTests.InvokeHelper(query, helper, deadline.Token));
        Assert.Equal($"The node's ledger is in era {era}, which these helpers cannot query.", failure.Message);
        Assert.False(query.IsAcquired);
        List<byte[]> sent = replay.ReadSentPayloads();
        Assert.Equal(3, sent.Count);
        Assert.Equal(PreprodFixtureTests.Wire("c4-out-p7-003.cbor"), sent[1]);
        Assert.Equal(PreprodFixtureTests.Wire("c1-out-p7-004.cbor"), sent[2]);
    }

    [Theory]
    [MemberData(nameof(Mismatches))]
    public async Task EraMismatchNamesTheQueryAndLedgerEras(string helper, string hex, string sha256, string queryEra, string ledgerEra)
    {
        byte[] golden = Convert.FromHexString(hex);
        Assert.Equal(sha256, Convert.ToHexStringLower(SHA256.HashData(golden)));
        using ProtocolReplay replay = Conversation(helper, 6, [0x82, 0x04, .. golden]);
        await using LocalStateQuery query = new(replay.Channel);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() => HelperVersionGuardTests.InvokeHelper(query, helper, deadline.Token));
        Assert.Equal($"Era mismatch: the query is for {queryEra}, but the node's ledger is in {ledgerEra}.", failure.Message);
        Assert.False(query.IsAcquired);
    }

    // SYNTHETIC typed-error replies (not taken from an independent source): wrong payload type, era with null name,
    // era with three items, the era-mismatch golden sent to the non-era-specific era query, and an integer sent as a system start and as an era history.
    [Theory]
    [InlineData("input", "82048101")]
    [InlineData("input", "8204828201f68200654279726f6e")]
    [InlineData("input", "8204828301675368656c6c65798200654279726f6e8200654279726f6e")]
    [InlineData("era", "8204" + Byron)]
    [InlineData("system-start", "820401")]
    [InlineData("era-history", "820401")]
    public async Task UndecodableResultIsAnInvalidOperation(string helper, string reply)
    {
        using ProtocolReplay replay = Conversation(helper, 6, Convert.FromHexString(reply));
        await using LocalStateQuery query = new(replay.Channel);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() => HelperVersionGuardTests.InvokeHelper(query, helper, deadline.Token));
        Assert.StartsWith("Failed to deserialize response: ", failure.Message, StringComparison.Ordinal);
        _ = Assert.IsAssignableFrom<CborDecodeException>(failure.InnerException);
        Assert.False(query.IsAcquired);
    }

    // The script and key credentials of L's goldens (cardano-ledger 8af7a3a915, libs/cardano-ledger-api/golden/conway/).
    private const string ScriptHex = "a646474b8f5431261506b6c273d307c7569a4eb6c96b42dd4a29520a";
    private const string KeyHex = "e0a714319812c3f773ba04ec5d6b3ffcd5aad85006805b047b082541";
    private static readonly Credential Script = Credential.Create(1, Hash28.Parse(ScriptHex));
    private static readonly Credential Key = Credential.Create(0, Hash28.Parse(KeyHex));

    // A helper's answer to one result, [4, [value]], the value in the one-item era-match wrapper, in Conway; the answer's bytes are the wrapper's.
    private static async Task<CborRecord> ReadAnswerAsync(string helper, byte[] value)
    {
        byte[] wrapped = [0x81, .. value];
        using ProtocolReplay replay = Conversation(helper, 6, [0x82, 0x04, .. wrapped]);
        await using LocalStateQuery query = new(replay.Channel);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        CborRecord answer = await HelperVersionGuardTests.InvokeHelper(query, helper, deadline.Token);
        Assert.Equal(wrapped, answer.Raw.ToArray());
        return answer;
    }

    // The node's Acquired (c1-in-p7-002); for an era-specific helper the era answer [4, era] (SYNTHETIC, not taken from
    // an independent source; for era 6 it is the capture c1-in-p7-005); then the given results.
    internal static ProtocolReplay Conversation(string helper, int era, params byte[][] results)
    {
        byte[][] eraAnswer = helper is "era" or "system-start" or "era-history" ? [] : [[0x82, 0x04, (byte)era]];
        return new(ProtocolType.LocalStateQuery, [PreprodFixtureTests.Wire("c1-in-p7-002.cbor"), .. eraAnswer, .. results]);
    }
}
