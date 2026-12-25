using System.Reflection;
using System.Text.Json;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.Cek;
using Chrysalis.Plutus.Types;
using Chrysalis.Plutus.VM.EvalTx;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Fees;
using Chrysalis.Wallet.Utils;
using SAIB.Cbor.Serialization;
using Xunit;
using CodecPlutusData = Chrysalis.Codec.Types.Cardano.Core.Common.PlutusData;
using static Chrysalis.Tx.Test.Cli.CliVectors;

namespace Chrysalis.Tx.Test;

public sealed partial class LegacyScriptContextTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    private static readonly byte[] PayAddress = [0x60, .. new byte[28]];
    private static readonly ResolvedInput Funds = new(TransactionInput.Create(new TxId(new byte[32]), 7),
        PostAlonzoTransactionOutput.Create(new AddressBytes(PayAddress), Lovelace.Create(5_000_000)));
    private static readonly ResolvedInput Reference = new(TransactionInput.Create(new TxId(Enumerable.Repeat((byte)1, 32).ToArray()), 2), Funds.Output);
    private static readonly CodecPlutusData Datum = PlutusInt.Create(42);
    private static readonly byte[] DatumHash = HashUtil.Blake2b256(CborSerializer.Serialize(Datum));
    private const ulong Fee = 200_000;
    private const string AdaFee = "Map [(B #, Map [(B #, I 200000)])]";

    [Theory]
    [InlineData("F07")]
    [InlineData("F08")]
    [InlineData("F09")]
    public void CliScriptSpendsEvaluateToTheCliUnits(string id)
    {
        JsonElement row = fixture.Row(id);
        PostMaryTransaction tx = fixture.Tx(row);
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value);
        RedeemerInfo declared = Assert.Single(ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers));
        EvaluationResult actual = Assert.Single(ScriptContextBuilder.EvaluateTx(Assert.IsType<ConwayTransactionBody>(tx.Body.Value),
            witnesses, CliInputs(row), SlotNetworkConfig.Preview, fixture.Pp(row).CostModelsForScriptLanguage));
        Assert.Equal((declared.Tag, declared.Index, declared.ExUnitsMem, declared.ExUnitsSteps), (actual.RedeemerTag, actual.Index, actual.ExUnits.Mem, actual.ExUnits.Steps));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AMintGetsItsRedeemerAndContext(int language)
    {
        Script probe = Probe(language, "red ctx", EqualsData("red", Data("I 9")),
            $"[ [ (builtin equalsInteger) {Tag("ctx")} ] (con integer 0) ]",
            $"[ (force (builtin nullList)) {Drop(Fields("ctx"), 2)} ]",
            $"[ [ (builtin equalsInteger) {Tag(Field("ctx", 1))} ] (con integer 0) ]");
        _ = Assert.Single(Evaluate(Mint(probe), [Funds]));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(Mint(Probe(language, "red")), [Funds]));
        _ = Assert.IsAssignableFrom<EvaluationException>(error.InnerException);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ASpendGetsItsDatumRedeemerAndContext(int language)
    {
        string purpose = $"Constr 1 [Constr 0 [Constr 0 [B #{Funds.Outref.TransactionId}], I 7]]";
        Script probe = Probe(language, "datum red ctx", EqualsData("datum", Data("I 42")), EqualsData("red", Data("I 9")),
            EqualsData(Field("ctx", 1), Data(purpose)));
        DatumOption option = language == 1 ? DatumHashOption.Create(new DatumHash(DatumHash)) : InlineDatumOption.From(Datum);
        (TransactionBuilder builder, ResolvedInput input) = Spend(probe, option, language == 1 ? Datum : null);
        _ = Assert.Single(Evaluate(builder, [input]));
        (builder, input) = Spend(Probe(language, "datum red"), option, language == 1 ? Datum : null);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(builder, [input]));
        _ = Assert.IsAssignableFrom<EvaluationException>(error.InnerException);
    }

    [Theory]
    [InlineData(1, "none")]
    [InlineData(1, "unmatched")]
    [InlineData(1, "mismatched")]
    [InlineData(2, "none")]
    [InlineData(2, "unmatched")]
    [InlineData(2, "mismatched")]
    [InlineData(3, "unmatched")]
    [InlineData(3, "mismatched")]
    public void ASpendWithoutItsDatumIsRefused(int language, string how)
    {
        (TransactionBuilder builder, ResolvedInput input) = Spend(Probe(language, "datum red ctx"),
            how == "none" ? null : DatumHashOption.Create(new DatumHash(DatumHash)), how == "mismatched" ? PlutusInt.Create(41) : null);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(builder, [input]));
        Assert.Null(error.InnerException);
        Assert.Contains($"Plutus V{language}", error.Message, StringComparison.Ordinal);
        Assert.Contains($"{input.Outref.TransactionId}#{input.Outref.Index}", error.Message, StringComparison.Ordinal);
        Assert.Contains(how == "none" ? "no datum" : Hex(DatumHash), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AV3SpendWithNoDatumEvaluates()
    {
        (TransactionBuilder builder, ResolvedInput input) = Spend(Probe(3, "ctx"), null);
        _ = Assert.Single(Evaluate(builder, [input]));
    }

    [Theory]
    [InlineData(1, "voting procedures")]
    [InlineData(1, "proposal procedures")]
    [InlineData(1, "donation")]
    [InlineData(1, "treasury value")]
    [InlineData(1, "zero treasury value")]
    [InlineData(2, "voting procedures")]
    [InlineData(2, "proposal procedures")]
    [InlineData(2, "donation")]
    [InlineData(2, "treasury value")]
    [InlineData(2, "zero treasury value")]
    public void GovernanceFieldsAreRefused(int language, string field)
    {
        TransactionBuilder builder = GovernanceMint(language, field);
        NotSupportedException error = Assert.Throws<NotSupportedException>(() => Evaluate(builder, [Funds]));
        Assert.Contains($"Plutus V{language}", error.Message, StringComparison.Ordinal);
        Assert.Contains(field == "zero treasury value" ? "treasury value" : field, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ADonationOfZeroIsAllowed(int language) =>
        _ = Assert.Single(Evaluate(Mint(Probe(language, "red ctx")).SetDonation(0), [Funds]));

    [Fact]
    public void AV3ScriptSeesGovernanceFields()
    {
        foreach (string field in new[] { "voting procedures", "proposal procedures", "donation", "treasury value" })
        {
            _ = Assert.Single(Evaluate(GovernanceMint(3, field), [Funds]));
        }
    }

    [Fact]
    public void VotingScriptsRunByTheLedgersVoterOrder()
    {
        (TransactionBuilder builder, _, _, _) = Voting(swap: false);
        IReadOnlyList<EvaluationResult> results = Evaluate(builder, [Funds]);
        Assert.Collection(results, r => CheckResult(r, 0, tag: 4), r => CheckResult(r, 2, tag: 4));
    }

    [Fact]
    public void AVotingProbeGivenTheOtherVotersHashFails()
    {
        (TransactionBuilder builder, _, _, _) = Voting(swap: true);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(builder, [Funds]));
        Assert.Contains("vote:0", error.Message, StringComparison.Ordinal);
        _ = Assert.IsAssignableFrom<EvaluationException>(error.InnerException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheVotingProbeReadsItsScriptInfo(bool swapped)
    {
        (TransactionBuilder builder, Script a, _, List<Voter> voters) = Voting(swapped);
        if (swapped) { _ = Assert.ThrowsAny<EvaluationException>(() => Direct(builder, a, 4, 0, voters, [])); }
        else { Assert.True(Direct(builder, a, 4, 0, voters, []).Mem > 0); }
    }

    [Theory]
    [InlineData("drep key", 2)]
    [InlineData("pool", 4)]
    [InlineData("missing script", 3)]
    public void AVoteRedeemerWithoutAScriptIsRefused(string what, int voterTag)
    {
        TransactionBuilder builder = new TransactionBuilder().SetFee(Fee).SetVotingProcedures(Votes((voterTag, Hash0)))
            .SetRedeemers(RedeemerWire((4, 0, Datum)));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(builder, []));
        Assert.Null(error.InnerException);
        Assert.Equal(what == "missing script" ? $"Voting script not found: {Hash0}" : "Voter does not have a script credential", error.Message);
    }

    [Theory]
    [InlineData("parameter change")]
    [InlineData("treasury withdrawal")]
    public void AProposingScriptSeesItsProposal(string action)
    {
        (TransactionBuilder builder, _, _) = Proposing(action, mismatch: false);
        CheckResult(Assert.Single(Evaluate(builder, [])), 1, tag: 5);
    }

    [Fact]
    public void AProposingProbeGivenAnotherHashFails()
    {
        (TransactionBuilder builder, _, _) = Proposing("parameter change", mismatch: true);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(builder, []));
        Assert.Contains("propose:1", error.Message, StringComparison.Ordinal);
        _ = Assert.IsAssignableFrom<EvaluationException>(error.InnerException);
    }

    [Fact]
    public void TheProposingProbeReadsTheLedgersScriptInfo()
    {
        (TransactionBuilder builder, Script probe, List<ProposalProcedure> proposals) = Proposing("parameter change", mismatch: false);
        Assert.True(Direct(builder, probe, 5, 1, [], proposals).Mem > 0);
    }

    [Fact]
    public void TheProposingContextOfAParameterChangeIsTheLedgers()
    {
        ProposalProcedure first = Proposal(InfoAction.Create());
        ProposalProcedure last = Proposal(ParameterChangeAction.Create(SparseUpdate(), null, ScriptHash.Parse(Hash1)), scriptAccount: true);
        TransactionBuilder builder = new TransactionBuilder().SetFee(Fee).AddProposalProcedure(first).AddProposalProcedure(last)
            .SetRedeemers(RedeemerWire((5, 1, Datum)));
        UplcDataConstr view = View(builder);
        PostAlonzoTransactionWitnessSet witnesses = builder.BuildWitnessSet();
        RedeemerInfo redeemer = Assert.Single(ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers));
        UplcDataConstr context = Assert.IsType<UplcDataConstr>(ScriptContextBuilder.BuildScriptContextV3(view, redeemer, [], null,
            [], [], [], [first, last], DataLookupTable.FromTransaction(witnesses, [])));
        const string expected = $"Constr 5 [I 1, Constr 0 [I 7, Constr 1 [B #{Hash0}], Constr 0 [Constr 1 [], {SparseParameters}, Constr 0 [B #{Hash1}]]]]";
        Assert.Equal((expected, $"Map [({expected}, I 42)]"), (Show(context.Fields[2]), Show(view.Fields[9])));
    }

    [Theory]
    [InlineData("info action")]
    [InlineData("no policy")]
    [InlineData("missing script")]
    public void AProposeRedeemerWithoutAScriptIsRefused(string what)
    {
        GovAction action = what == "info action" ? InfoAction.Create() : ParameterChangeAction.Create(SparseUpdate(), null,
            what == "missing script" ? ScriptHash.Parse(HashA) : null);
        TransactionBuilder builder = new TransactionBuilder().SetFee(Fee).AddProposalProcedure(Proposal(action))
            .SetRedeemers(RedeemerWire((5, 0, Datum)));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(builder, []));
        Assert.Equal(what == "missing script" ? $"Proposal script not found: {HashA.ToUpperInvariant()}" : "Proposal does not have a policy script", error.Message);
        Assert.Null(error.InnerException);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ALegacyScriptCannotVote(int language)
    {
        Script script = Probe(language, "red ctx");
        TransactionBuilder builder = new TransactionBuilder().SetFee(Fee).AddPlutusScript(script).SetVotingProcedures(Votes((3, script.HashHex())))
            .SetRedeemers(RedeemerWire((4, 0, Datum)));
        PostAlonzoTransactionWitnessSet witnesses = builder.BuildWitnessSet();
        RedeemerInfo redeemer = Assert.Single(ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers));
        (_, int found, UplcData? datum) = ScriptContextBuilder.FindScript(redeemer, builder.BuildBody(), [], DataLookupTable.FromTransaction(witnesses, []));
        Assert.Equal(language, found);
        Assert.Null(datum);
        NotSupportedException error = Assert.Throws<NotSupportedException>(() => Evaluate(builder, []));
        Assert.Equal($"Plutus V{language} cannot translate a transaction with voting procedures.", error.Message);
    }

    [Fact]
    public void TheVotesMapHasTheLedgersOrder()
    {
        (TransactionBuilder builder, Script a, Script b, List<Voter> voters) = Voting(swap: false);
        builder.Votes!.Value[voters[0]].Value.Add(GovActionId.Create(new TxId(new byte[32]), 0), VotingProcedure.Create(0, null));
        string tx = new('0', 64);
        string yes = $"(Constr 0 [B #{tx}, I 1], Constr 1 [])";
        Assert.Equal($"Map [(Constr 0 [Constr 1 [B #{a.HashHex()}]], Map [(Constr 0 [B #{tx}, I 0], Constr 0 []), {yes}]), "
            + $"(Constr 0 [Constr 0 [B #{Hash0}]], Map [{yes}]), (Constr 1 [Constr 1 [B #{b.HashHex()}]], Map [{yes}]), "
            + $"(Constr 1 [Constr 0 [B #{Hash1}]], Map [{yes}]), (Constr 2 [B #{HashA}], Map [{yes}])]", Show(View(builder).Fields[12]));
    }

    [Theory]
    [InlineData("full parameter change")]
    [InlineData("sparse parameter change")]
    [InlineData("cost models from bytes")]
    [InlineData("hard fork")]
    [InlineData("treasury withdrawal")]
    [InlineData("no confidence")]
    [InlineData("committee update")]
    [InlineData("new constitution")]
    [InlineData("info")]
    public void AProposalHasTheLedgersShape(string action)
    {
        GovActionId previous = GovActionId.Create(new TxId(new byte[32]), 4);
        string prev = $"Constr 0 [Constr 0 [B #{previous.TransactionId}, I 4]]";
        const string none = "Constr 1 []", policy = $"Constr 0 [B #{HashA}]", key = $"Constr 0 [B #{Hash0}]", script = $"Constr 1 [B #{Hash1}]";
        ScriptHash hash = ScriptHash.Parse(HashA);
        Credential keyMember = Credential.Create(0, Hash28.Parse(Hash0)), scriptMember = Credential.Create(1, Hash28.Parse(Hash1));
        CborMap<RewardAccount, ulong> withdrawals = CborMap<RewardAccount, ulong>.Create(
        [
            new(new RewardAccount(Convert.FromHexString("e1" + Hash1)), 50),
            new(new RewardAccount(Convert.FromHexString("f1" + Hash0)), 30),
            new(new RewardAccount(Convert.FromHexString("e0" + Hash0)), 20),
            new(new RewardAccount(Convert.FromHexString("f0" + Hash0)), 10),
            new(new RewardAccount(Convert.FromHexString("e1" + Hash0)), 40)
        ]);
        ParameterChangeAction wire = CborSerializer.Deserialize<ParameterChangeAction>(Convert.FromHexString("8400F6A112A20082012103820323F6"));
        if (action == "cost models from bytes")
        {
            ConwayProtocolParamUpdate update = Assert.IsType<ConwayProtocolParamUpdate>(wire.ProtocolParamUpdate.Value);
            Assert.Equal(2, update.CostModels!.PlutusV1!.Value.Count);
        }
        (GovAction Action, string Expected) test = action switch
        {
            "full parameter change" => (ParameterChangeAction.Create(FullUpdate(), previous, hash), $"Constr 0 [{prev}, {FullParameters}, {policy}]"),
            "sparse parameter change" => (ParameterChangeAction.Create(SparseUpdate(), null, null), $"Constr 0 [{none}, {SparseParameters}, {none}]"),
            "cost models from bytes" => (wire, $"Constr 0 [{none}, Map [(I 18, Map [(I 0, List [I 1, I -2]), (I 3, List [I 3, I -4])])], {none}]"),
            "hard fork" => (HardForkInitiationAction.Create(ProtocolVersion.Create(10, 2), previous), $"Constr 1 [{prev}, Constr 0 [I 10, I 2]]"),
            "treasury withdrawal" => (TreasuryWithdrawalsAction.Create(withdrawals, hash),
                $"Constr 2 [Map [(Constr 1 [B #{Hash0}], I 10), ({key}, I 20), (Constr 1 [B #{Hash0}], I 30), ({key}, I 40), (Constr 0 [B #{Hash1}], I 50)], {policy}]"),
            "no confidence" => (NoConfidence.Create(previous), $"Constr 3 [{prev}]"),
            "committee update" => (UpdateCommittee.Create(CborList.Create([keyMember, scriptMember]),
                new MemberTermLimits(new() { [keyMember] = 91, [scriptMember] = 92 }), new CborRationalNumber(4, 6)),
                $"Constr 4 [{none}, List [{script}, {key}], Map [({script}, I 92), ({key}, I 91)], Constr 0 [I 2, I 3]]"),
            "new constitution" => (NewConstitution.Create(Constitution.Create(GovAnchor, hash), previous), $"Constr 5 [{prev}, Constr 0 [{policy}]]"),
            "info" => (InfoAction.Create(), "Constr 6 []"),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        bool scriptAccount = action == "hard fork";
        UplcDataConstr proposal = ViewProposal(Proposal(test.Action, scriptAccount));
        Assert.Equal($"Constr 0 [I 7, Constr {(scriptAccount ? 1 : 0)} [B #{Hash0}], {test.Expected}]", Show(proposal));
        if (action == "full parameter change")
        {
            UplcDataMap changed = Assert.IsType<UplcDataMap>(Assert.IsType<UplcDataConstr>(proposal.Fields[2]).Fields[1]);
            Assert.Equal(30, changed.Entries.Length);
            Assert.Equal(Enumerable.Range(0, 12).Concat(Enumerable.Range(16, 18)), changed.Entries.Select(p => (int)Assert.IsType<UplcDataInteger>(p.Key).Value));
        }
    }

    [Theory]
    [InlineData(0UL, "Constr 1 []")]
    [InlineData(1UL, "Constr 0 [I 1]")]
    public void TheDonationFieldFollowsTheLedger(ulong donation, string expected) =>
        Assert.Equal(expected, Show(View(new TransactionBuilder().SetFee(Fee).SetDonation(donation)).Fields[15]));

    [Fact]
    public void ARegistrationDepositIsShownAtTheCurrentProtocolVersion()
    {
        Credential credential = Credential.Create(0, new Hash28(new byte[28]));
        Script policy = Probe(3, "ctx", EqualsData(Field(Field("ctx", 0), 5),
            Data($"List [Constr 0 [Constr 0 [B #{Hash0}], Constr 0 [I 300]], Constr 1 [Constr 0 [B #{Hash0}], Constr 0 [I 400]]]")));
        TransactionBuilder builder = Mint(policy).AddCertificate(RegCert.Create(credential, 300))
            .AddCertificate(UnRegCert.Create(credential, 400));
        CheckResult(Assert.Single(Evaluate(builder, [Funds])), 0);
    }

    [Theory]
    [InlineData(9, false, true)]
    [InlineData(9, true, false)]
    [InlineData(10, true, true)]
    [InlineData(10, false, false)]
    [InlineData(11, true, true)]
    public void ACertifyingScriptSeesTheDepositOfItsProtocolVersion(int version, bool deposit, bool passes)
    {
        string view = Field("ctx", 0), scriptCert = Field(Field("ctx", 2), 1), expected = Field("ctx", 1);
        string key = $"[ (force (force (builtin fstPair))) [ (force (builtin headList)) [ (builtin unMapData) {Field(view, 9)} ] ] ]";
        string cert = $"[ (force (builtin headList)) [ (builtin unListData) {Field(view, 5)} ] ]";
        Script probe = Probe(3, "ctx", EqualsData(Field(scriptCert, 1), expected), EqualsData(Field(Field(key, 1), 1), expected),
            EqualsData(Field(cert, 1), expected));
        TransactionBuilder builder = Certifying(probe, deposit);
        if (passes) { CheckResult(Assert.Single(Evaluate(builder, [], version)), 0, tag: 2); }
        else { _ = Assert.IsAssignableFrom<EvaluationException>(Assert.Throws<InvalidOperationException>(() => Evaluate(builder, [], version)).InnerException); }
    }

    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    public void TheNewOverloadsFollowTheProtocolVersion(int version)
    {
        Credential credential = Credential.Create(0, new Hash28(new byte[28]));
        List<Certificate> certificates = [RegCert.Create(credential, 300), UnRegCert.Create(credential, 400)];
        TransactionBuilder builder = new TransactionBuilder().SetFee(Fee).AddCertificate(certificates[0]).AddCertificate(certificates[1])
            .SetRedeemers(RedeemerWire((2, 0, Datum), (2, 1, Datum)));
        ConwayTransactionBody body = builder.BuildBody();
        PostAlonzoTransactionWitnessSet witnesses = builder.BuildWitnessSet();
        DataLookupTable lookup = DataLookupTable.FromTransaction(witnesses, []);
        List<RedeemerInfo> redeemers = ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers);
        UplcDataConstr view = Assert.IsType<UplcDataConstr>(ScriptContextBuilder.BuildTxInfoV3(body, witnesses, [], null, version));
        UplcData latest = ScriptContextBuilder.BuildTxInfoV3(body, witnesses, [], null, 11);
        Assert.Equal(Show(latest), Show(ScriptContextBuilder.BuildTxInfoV3(body, witnesses, [], null)));
        string reg = $"Constr 0 [Constr 0 [B #{Hash0}], {(version == 10 ? "Constr 0 [I 300]" : "Constr 1 []")}]";
        string unreg = $"Constr 1 [Constr 0 [B #{Hash0}], {(version == 10 ? "Constr 0 [I 400]" : "Constr 1 []")}]";
        Assert.Equal($"List [{reg}, {unreg}]", Show(view.Fields[5]));
        Assert.Equal($"Map [(Constr 3 [I 0, {reg}], I 42), (Constr 3 [I 1, {unreg}], I 42)]", Show(view.Fields[9]));
        foreach (RedeemerInfo redeemer in redeemers)
        {
            UplcDataConstr context = Assert.IsType<UplcDataConstr>(ScriptContextBuilder.BuildScriptContextV3(view, redeemer, [], null, certificates, [], [], [], lookup, version));
            Assert.Equal($"Constr 3 [I {redeemer.Index}, {(redeemer.Index == 0 ? reg : unreg)}]", Show(context.Fields[2]));
            Assert.Equal(Show(ScriptContextBuilder.BuildScriptContextV3(latest, redeemer, [], null, certificates, [], [], [], lookup, 11)),
                Show(ScriptContextBuilder.BuildScriptContextV3(latest, redeemer, [], null, certificates, [], [], [], lookup)));
        }
    }

    [Fact]
    public void AFailingCertificateScriptIsNamedCert()
    {
        TransactionBuilder builder = Certifying(Probe(3, "ctx", "(con bool False)"), deposit: true);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(builder, []));
        Assert.Contains("cert:0", error.Message, StringComparison.Ordinal);
        _ = Assert.IsAssignableFrom<EvaluationException>(error.InnerException);
    }

    [Theory]
    [InlineData("reserved network bit", "e2", 28)]
    [InlineData("too long", "e0", 29)]
    [InlineData("too short", "e0", 9)]
    [InlineData("empty in a legacy view", "", 0)]
    [InlineData("payment header on a return account", "00", 28)]
    [InlineData("short return account", "00", 4)]
    [InlineData("reward lookup", "f2", 28)]
    [InlineData("mint lookup beside an invalid withdrawal", "e2", 28)]
    public void AnInvalidRewardAccountIsRefused(string what, string header, int tail)
    {
        string account = header + new string('0', tail * 2);
        TransactionBuilder builder = new TransactionBuilder().SetFee(Fee);
        if (what == "mint lookup beside an invalid withdrawal") { builder = Mint(Probe(3, "ctx")); }
        bool proposal = what is "payment header on a return account" or "short return account" or "too long" or "too short";
        if (proposal)
        {
            _ = builder.AddProposalProcedure(ProposalProcedure.Create(7, new RewardAccount(Convert.FromHexString(account)), InfoAction.Create(), GovAnchor));
        }
        else if (what != "empty in a legacy view") { _ = builder.AddWithdrawal(account, 1); }
        ConwayTransactionBody body = builder.BuildBody();
        PostAlonzoTransactionWitnessSet witnesses = builder.BuildWitnessSet();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
        {
            if (proposal || what == "reserved network bit")
            { _ = ScriptContextBuilder.BuildTxInfoV3(body, witnesses, [], null); }
            else if (what == "empty in a legacy view")
            { _ = ScriptContextBuilder.BuildLegacyTxInfo(2, body, witnesses, [], null, [], null, [], [(new RewardAccount(ReadOnlyMemory<byte>.Empty), 1)], []); }
            else
            {
                bool reward = what == "reward lookup";
                _ = ScriptContextBuilder.FindScript(new RedeemerInfo(reward ? 3 : 1, 0, [], 0, 0), body, reward ? [] : [Funds],
                    DataLookupTable.FromTransaction(witnesses, []));
            }
        });
        Assert.Equal("Invalid reward account", error.Message);
    }

    /// <summary>A short account among the withdrawals of a treasury action is refused before the accounts are sorted.</summary>
    [Fact]
    public void AShortTreasuryWithdrawalAccountIsRefusedBeforeItIsSorted()
    {
        RewardAccount valid = new(Convert.FromHexString("e0" + new string('1', 56)));
        CborMap<RewardAccount, ulong> withdrawals = CborMap<RewardAccount, ulong>.Create(
        [
            new(valid, 1),
            new(new RewardAccount(Convert.FromHexString("e0" + new string('0', 54))), 2)
        ]);
        TransactionBuilder builder = new TransactionBuilder().SetFee(Fee);
        _ = builder.AddProposalProcedure(ProposalProcedure.Create(7, valid, TreasuryWithdrawalsAction.Create(withdrawals, null), GovAnchor));
        ConwayTransactionBody body = builder.BuildBody();
        PostAlonzoTransactionWitnessSet witnesses = builder.BuildWitnessSet();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => ScriptContextBuilder.BuildTxInfoV3(body, witnesses, [], null));
        Assert.Equal("Invalid reward account", error.Message);
    }

    [Fact]
    public void AnInputWithAnEmptyAddressIsRefused()
    {
        ResolvedInput input = new(Funds.Outref, PostAlonzoTransactionOutput.Create(new AddressBytes(ReadOnlyMemory<byte>.Empty), Lovelace.Create(5_000_000)));
        TransactionBuilder builder = new TransactionBuilder().AddInput(input.Outref).SetFee(Fee);
        ConwayTransactionBody body = builder.BuildBody();
        PostAlonzoTransactionWitnessSet witnesses = builder.BuildWitnessSet();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => ScriptContextBuilder.BuildTxInfoV3(body, witnesses, [input], null));
        Assert.Equal("Invalid address", error.Message);
    }

    [Fact]
    public void EveryRewardAccountHeaderTheLedgerAcceptsIsRead()
    {
        TransactionBuilder builder = new TransactionBuilder().SetFee(Fee)
            .AddWithdrawal("e1" + Hash0, 4).AddWithdrawal("f0" + Hash0, 1)
            .AddWithdrawal("e0" + Hash0, 2).AddWithdrawal("f1" + Hash0, 3);
        Assert.Equal($"Map [(Constr 1 [B #{Hash0}], I 1), (Constr 0 [B #{Hash0}], I 2), (Constr 1 [B #{Hash0}], I 3), (Constr 0 [B #{Hash0}], I 4)]",
            Show(View(builder).Fields[6]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void DuplicateWitnessDatumsAreOneEntry(int language)
    {
        PostAlonzoTransactionWitnessSet witnesses = CborSerializer.Deserialize<PostAlonzoTransactionWitnessSet>(Convert.FromHexString("A10482182A182A"));
        Assert.Equal(2, witnesses.PlutusDataSet!.Value.Count);
        ConwayTransactionBody body = new TransactionBuilder().SetFee(Fee).BuildBody();
        UplcData view = language == 3 ? ScriptContextBuilder.BuildTxInfoV3(body, witnesses, [], null)
            : ScriptContextBuilder.BuildLegacyTxInfo(language, body, witnesses, [], null, [], null, [], [], []);
        UplcData entry = Assert.IsType<UplcDataConstr>(view).Fields[language == 1 ? 8 : 10];
        if (language == 1) { _ = Assert.Single(Assert.IsType<UplcDataList>(entry).Values); }
        else { _ = Assert.Single(Assert.IsType<UplcDataMap>(entry).Entries); }
    }

    [Theory]
    [InlineData("parameter 14")]
    [InlineData("parameter 35")]
    [InlineData("older form, common parameters")]
    [InlineData("zero denominator in a threshold")]
    [InlineData("zero denominator in a parameter")]
    public void AnUntranslatableProposalIsRefusedAndAnEquivalentOneIsNot(string what)
    {
        if (what == "parameter 14")
        {
            ParameterChangeAction wire = CborSerializer.Deserialize<ParameterChangeAction>(Convert.FromHexString("8400F6A10E0AF6"));
            _ = Assert.IsType<BabbageProtocolParamUpdate>(wire.ProtocolParamUpdate.Value);
            NotSupportedException error = Assert.Throws<NotSupportedException>(() => ViewProposal(Proposal(wire)));
            Assert.Equal("A parameter change holds a protocol parameter Conway does not have (12 to 15).", error.Message);
        }
        else if (what == "parameter 35")
        {
            // SYNTHETIC: [0, nil, {35: 10}, nil], an update that holds a Dijkstra parameter.
            ParameterChangeAction wire = CborSerializer.Deserialize<ParameterChangeAction>(Convert.FromHexString("8400F6A118230AF6"));
            _ = Assert.IsType<DijkstraProtocolParamUpdate>(wire.ProtocolParamUpdate.Value);
            NotSupportedException error = Assert.Throws<NotSupportedException>(() => ViewProposal(Proposal(wire)));
            Assert.Equal("A parameter change holds a Dijkstra protocol parameter (34 to 56), which a script context does not carry yet.", error.Message);
        }
        else if (what == "older form, common parameters")
        {
            ProtocolParamUpdate older = BabbageProtocolParamUpdate.Create(minFeeA: 1, minPoolCost: 2);
            ProtocolParamUpdate current = ConwayProtocolParamUpdate.Create(minFeeA: 1, minPoolCost: 2);
            _ = Assert.IsType<ConwayProtocolParamUpdate>(CborSerializer.Deserialize<ProtocolParamUpdate>(CborSerializer.Serialize(older)).Value);
            const string expected = $"Constr 0 [I 7, Constr 0 [B #{Hash0}], Constr 0 [Constr 1 [], Map [(I 0, I 1), (I 16, I 2)], Constr 1 []]]";
            Assert.Equal((expected, expected), (Show(ViewProposal(Proposal(ParameterChangeAction.Create(older)))),
                Show(ViewProposal(Proposal(ParameterChangeAction.Create(current))))));
        }
        else
        {
            CborRationalNumber ratio = new(1, 0);
            GovAction action = what == "zero denominator in a threshold" ? UpdateCommittee.Create(CborList.Create<Credential>([]), new MemberTermLimits([]), ratio)
                : ParameterChangeAction.Create(ConwayProtocolParamUpdate.Create(poolPledgeInfluence: ratio));
            Assert.Equal("A ratio has a zero denominator.", Assert.Throws<InvalidOperationException>(() => ViewProposal(Proposal(action))).Message);
        }
    }

    [Theory]
    [InlineData("input")]
    [InlineData("reference input")]
    [InlineData("output")]
    public void V1RefusesAnInlineDatum(string where)
    {
        (TransactionBuilder builder, ResolvedInput[] inputs) = InlineMint(1, where);
        NotSupportedException error = Assert.Throws<NotSupportedException>(() => Evaluate(builder, inputs));
        Assert.Contains("Plutus V1", error.Message, StringComparison.Ordinal);
        Assert.Contains("inline datum", error.Message, StringComparison.Ordinal);
        Assert.Contains(where switch { "input" => $"input {Funds.Outref.TransactionId}#7", "reference input" => "reference input", _ => "output" }, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void V2AcceptsInlineDatums()
    {
        (TransactionBuilder builder, ResolvedInput[] inputs) = InlineMint(2, "all");
        _ = Assert.Single(Evaluate(builder, inputs));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ACertificateWithNoV1FormIsRefused(int language)
    {
        TransactionBuilder builder = Mint(Probe(language, "red ctx"))
            .AddCertificate(VoteDelegCert.Create(Credential.Create(0, new Hash28(new byte[28])), Abstain.Create()));
        NotSupportedException error = Assert.Throws<NotSupportedException>(() => Evaluate(builder, [Funds]));
        Assert.Contains($"Plutus V{language}", error.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(VoteDelegCert), error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AByronAddressIsRefused(int language)
    {
        JsonElement row = fixture.Row("F01b");
        using JsonDocument entries = JsonDocument.Parse(fixture.Vectors.Bytes(Text(row, "utxo")));
        AddressBytes byron = new(CborSerializer.Serialize(ByronAddress.FromBase58(Text(entries.RootElement.EnumerateObject().Single().Value, "address"))));
        TransactionBuilder builder = Mint(Probe(language, language == 3 ? "ctx" : "red ctx")).AddOutput(PostAlonzoTransactionOutput.Create(byron, Lovelace.Create(1)));
        Assert.Contains("Byron address", Assert.Throws<NotSupportedException>(() => Evaluate(builder, [Funds])).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APointerAddressHasItsThreeNumbers()
    {
        byte[] pointer = [0x40, .. new byte[28], 0x81, 0x02, 3, 4];
        UplcDataConstr output = V3Output(new TransactionBuilder().AddOutput(new OutputBuilder(pointer, Lovelace.Create(1))));
        Assert.Equal($"Constr 0 [Constr 0 [B #{new string('0', 56)}], Constr 0 [Constr 1 [I 130, I 3, I 4]]]", Show(output.Fields[0]));
    }

    // The ledger shows a pointer past 32, 16 and 16 bits as 0, 0, 0, and an enterprise address with bytes after its hash (an output
    // from before Babbage may hold one) without a staking part.
    [Theory]
    [InlineData("40", "8FFFFFFF7F83FF7F83FF7F", "Constr 0 [Constr 1 [I 4294967295, I 65535, I 65535]]")]
    [InlineData("40", "90808080000304", "Constr 0 [Constr 1 [I 0, I 0, I 0]]")]
    [InlineData("40", "0184800003", "Constr 0 [Constr 1 [I 0, I 0, I 0]]")]
    [InlineData("40", "0102848000", "Constr 0 [Constr 1 [I 0, I 0, I 0]]")]
    [InlineData("60", "00", "Constr 1 []")]
    public void AnAddressShowsItsStakingPartAsTheLedgerDoes(string header, string tail, string staking)
    {
        byte[] address = [.. Convert.FromHexString(header), .. new byte[28], .. Convert.FromHexString(tail)];
        UplcDataConstr output = V3Output(new TransactionBuilder().AddOutput(new OutputBuilder(address, Lovelace.Create(1))));
        Assert.Equal($"Constr 0 [Constr 0 [B #{new string('0', 56)}], {staking}]", Show(output.Fields[0]));
    }

    [Fact]
    public void AZeroLovelaceValueKeepsItsAdaEntry()
    {
        UplcDataConstr output = V3Output(new TransactionBuilder().AddOutput(new OutputBuilder(PayAddress,
            LovelaceWithMultiAsset.Create(0, TestScripts.OneToken(new string('1', 56))))));
        (UplcData key, UplcData value) = Assert.IsType<UplcDataMap>(output.Fields[1]).Entries[0];
        Assert.Equal("B #", Show(key));
        Assert.Equal("Map [(B #, I 0)]", Show(value));
    }

    [Theory]
    [InlineData("F07")]
    [InlineData("F08")]
    public async Task CompleteEvaluatesLegacySpendsToTheCliUnits(string id)
    {
        JsonElement row = fixture.Row(id);
        PostMaryTransaction seed = fixture.Tx(row);
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(seed.Witnesses.Value);
        RedeemerInfo declared = Assert.Single(ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers));
        List<ResolvedInput> inputs = CliInputs(row);
        ResolvedInput spend = inputs.Single(input => Outref(input.Outref) == Outref(seed.Body.Inputs.Single()));
        ResolvedInput collateral = inputs.Single(input => Outref(input.Outref) == Outref(seed.Body.Collateral!.Value.Single()));
        string pay = CliSnapshotProvider.Bech32(collateral.Output);
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(fixture.Pp(row), inputs, NetworkType.Preview))
            .PayLovelace(pay, 2_000_000).SetChangeAddress(pay).ProvideCollateral([collateral]);
        CodecPlutusData redeemer = CborSerializer.Deserialize<CodecPlutusData>(declared.DataCbor);
        if (id == "F07")
        {
            _ = builder.AddInput(spend, redeemer, Assert.Single(witnesses.PlutusDataSet!.Value))
                .ProvideScript(PlutusV1Script.Create(Assert.Single(witnesses.PlutusV1Scripts!.Value)));
        }
        else
        {
            ResolvedInput reference = inputs.Single(input => Outref(input.Outref) == Outref(seed.Body.ReferenceInputs!.Value.Single()));
            _ = builder.AddInput(spend, redeemer).AddReferenceInput(reference)
                .ProvideScript(PlutusV2Script.Create(Assert.Single(witnesses.PlutusV2Scripts!.Value)));
        }
        PostMaryTransaction tx = Assert.IsType<PostMaryTransaction>((await builder.CompleteAsync(TestContext.Current.CancellationToken)).Value);
        RedeemerInfo actual = Assert.Single(ScriptContextBuilder.ExtractRedeemers(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).Redeemers));
        Assert.Equal((declared.ExUnitsMem, declared.ExUnitsSteps), (actual.ExUnitsMem, actual.ExUnitsSteps));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ANativeReferenceScriptIsNotReadAsPlutus(int language)
    {
        NativeScript native = ScriptPubKey.Create(new KeyHash(new byte[28]));
        string address = $"Constr 0 [Constr 0 [B #{new string('0', 56)}], Constr 1 []]";
        string amount = "Map [(B #, Map [(B #, I 5000000)])]";
        string expected = language == 1
            ? $"List [Constr 0 [Constr 0 [Constr 0 [B #{Funds.Outref.TransactionId}], I 7], Constr 0 [{address}, {amount}, Constr 1 []]]]"
            : $"List [Constr 0 [Constr 0 [{(language == 2 ? $"Constr 0 [B #{Reference.Outref.TransactionId}]" : $"B #{Reference.Outref.TransactionId}")}, I 2], Constr 0 [{address}, {amount}, Constr 0 [], Constr 0 [B #{native.HashHex()}]]]]";
        Script probe = Probe(language, language == 3 ? "ctx" : "red ctx", EqualsData(Field(Field("ctx", 0), language == 1 ? 0 : 1), Data(expected)));
        TransactionBuilder builder = Mint(probe).AddReferenceInput(Reference.Outref);
        _ = Assert.Single(Evaluate(builder, [NativeReference(Funds, native), NativeReference(Reference, native)]));
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(3, 2)]
    [InlineData(1, 2)]
    public void EachScriptGetsItsOwnLanguagesView(int first, int second)
    {
        (TransactionBuilder builder, ulong firstIndex, ulong secondIndex) = MixedMint(first, second, swap: false);
        Assert.Collection(Evaluate(builder, [Funds]),
            result => CheckResult(result, firstIndex), result => CheckResult(result, secondIndex));
    }

    [Fact]
    public void AProbeGivenTheOtherPolicysRedeemerFails()
    {
        (TransactionBuilder builder, _, _) = MixedMint(2, 3, swap: true);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(builder, [Funds]));
        _ = Assert.IsAssignableFrom<EvaluationException>(error.InnerException);
    }

    [Theory]
    [InlineData(0, 7UL, "Redeemer spend:7 points at nothing (1 in the transaction).")]
    [InlineData(1, 5UL, "Redeemer mint:5 points at nothing (1 in the transaction).")]
    [InlineData(2, 0UL, "Redeemer cert:0 points at nothing (0 in the transaction).")]
    [InlineData(3, 0UL, "Redeemer reward:0 points at nothing (0 in the transaction).")]
    [InlineData(4, 0UL, "Redeemer vote:0 points at nothing (0 in the transaction).")]
    [InlineData(5, 0UL, "Redeemer propose:0 points at nothing (0 in the transaction).")]
    [InlineData(1, 2147483648UL, "Redeemer mint:2147483648 points at nothing (1 in the transaction).")]
    [InlineData(1, 4294967296UL, "Redeemer mint:4294967296 points at nothing (1 in the transaction).")]
    [InlineData(6, 0UL, "Unsupported redeemer tag: 6")]
    public void ARedeemerThatPointsAtNothingIsRefusedByItsPointer(int tag, ulong index, string expected)
    {
        TransactionBuilder builder = Mint(Probe(3, "ctx")).SetRedeemers(RedeemerWire((tag, index, PlutusInt.Create(0))));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(builder, [Funds]));
        Assert.Null(error.InnerException);
        Assert.Equal(expected, error.Message);
    }

    [Theory]
    [InlineData(0, 9UL, "Redeemer spend:9 points at nothing (1 in the transaction).")]
    [InlineData(4, 0UL, "Redeemer vote:0 points at nothing (0 in the transaction).")]
    [InlineData(0, 2147483648UL, "Redeemer spend:2147483648 points at nothing (1 in the transaction).")]
    [InlineData(6, 0UL, "Unsupported redeemer tag: 6")]
    public void AV3ViewRefusesAnotherRedeemerThatPointsAtNothing(int tag, ulong index, string expected)
    {
        TransactionBuilder builder = Mint(Probe(3, "ctx"))
            .SetRedeemers(RedeemerWire((1, 0, Datum), (tag, index, Datum)));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => View(builder, Funds));
        Assert.Equal(expected, error.Message);
    }

    [Theory]
    [InlineData(0, 2147483648UL)]
    [InlineData(4, 0UL)]
    public void AV2ViewRefusesASiblingRedeemerThatPointsAtNothing(int tag, ulong index)
    {
        TransactionBuilder builder = Mint(Probe(2, "red ctx"))
            .SetRedeemers(RedeemerWire((1, 0, PlutusInt.Create(0)), (tag, index, PlutusInt.Create(0))));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(builder, [Funds]));
        Assert.Null(error.InnerException);
        Assert.Contains($"tag {tag}", error.Message, StringComparison.Ordinal);
        Assert.Contains($"index {index}", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AV1ViewHasNoRedeemersMapSoFindScriptRefusesTheSibling()
    {
        TransactionBuilder builder = Mint(Probe(1, "red ctx"))
            .SetRedeemers(RedeemerWire((1, 0, PlutusInt.Create(0)), (0, 7, PlutusInt.Create(0))));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(builder, [Funds]));
        Assert.Null(error.InnerException);
        Assert.Equal("Redeemer spend:7 points at nothing (1 in the transaction).", error.Message);
    }

    // Known hashes of CBOR integers 1 and 2, in reverse hash order.
    private const string DatumOne = "ee155ace9c40292074cb6aff8c9ccdd273c81648ff1149ef36bcea6ebb8a3e25";
    private const string DatumTwo = "bb30a42c1e62f0afda5f0a4e8a562f7a13a24cea00ee81917b86b89e801314aa";
    private static readonly string PolicyHex = new('a', 56);
    private static readonly string LegacyAddress = $"Constr 0 [Constr 0 [B #{new string('0', 56)}], Constr 1 []]";
    private static readonly string FirstOutref = $"Constr 0 [Constr 0 [B #{new string('0', 64)}], I 7]";
    private static readonly string SecondOutref = $"Constr 0 [Constr 0 [B #{new string('c', 64)}], I 1]";
    private static readonly string KeyStake = $"Constr 0 [Constr 0 [B #{new string('8', 56)}]]";
    private static readonly string ScriptStake = $"Constr 0 [Constr 1 [B #{new string('7', 56)}]]";
    private static readonly string Pool = new('5', 56);
    private static readonly string Certificates = $"""
        List [Constr 0 [{KeyStake}], Constr 0 [{ScriptStake}], Constr 1 [{KeyStake}], Constr 1 [{ScriptStake}], Constr 2 [{KeyStake}, B #{Pool}], Constr 3 [B #{Pool}, B #{new string('6', 64)}], Constr 4 [B #{Pool}, I 11]]
        """;
    private const string Validity = "Constr 0 [Constr 0 [Constr 1 [I 1666656002000], Constr 1 []], Constr 0 [Constr 2 [], Constr 1 []]]";
    private static readonly string Signers = $"List [B #{new string('3', 56)}, B #{new string('4', 56)}]";
    private static readonly string TokenValue = $"Map [(B #, Map [(B #, I 3000000)]), (B #{PolicyHex}, Map [(B #00, I 1)])]";
    private static readonly string MintValue = $"Map [(B #, Map [(B #, I 0)]), (B #{PolicyHex}, Map [(B #00, I 1)])]";
    private const string FiveAda = "Map [(B #, Map [(B #, I 5000000)])]";

    [Fact]
    public void TheV1ViewHasTheLedgersShape()
    {
        UplcData view = LegacyView(1, out string id);
        Assert.Equal($"""
            Constr 0 [List [Constr 0 [{FirstOutref}, Constr 0 [{LegacyAddress}, {FiveAda}, Constr 1 []]], Constr 0 [{SecondOutref}, Constr 0 [{LegacyAddress}, {FiveAda}, Constr 1 []]]],
            List [Constr 0 [{LegacyAddress}, {TokenValue}, Constr 0 [B #{DatumOne}]]],
            {AdaFee}, {MintValue}, {Certificates},
            List [Constr 0 [{KeyStake}, I 17], Constr 0 [{ScriptStake}, I 13]],
            {Validity}, {Signers}, List [Constr 0 [B #{DatumTwo}, I 2], Constr 0 [B #{DatumOne}, I 1]], Constr 0 [B #{id}]]
            """.Replace("\n", " ", StringComparison.Ordinal), Show(view));
    }

    [Fact]
    public void TheV2ViewHasTheLedgersShape()
    {
        UplcData view = LegacyView(2, out string id);
        Assert.Equal($"""
            Constr 0 [List [Constr 0 [{FirstOutref}, Constr 0 [{LegacyAddress}, {FiveAda}, Constr 0 [], Constr 1 []]], Constr 0 [{SecondOutref}, Constr 0 [{LegacyAddress}, {FiveAda}, Constr 0 [], Constr 1 []]]],
            List [Constr 0 [Constr 0 [Constr 0 [B #{Reference.Outref.TransactionId}], I 2], Constr 0 [{LegacyAddress}, {FiveAda}, Constr 2 [I 42], Constr 1 []]]],
            List [Constr 0 [{LegacyAddress}, {TokenValue}, Constr 1 [B #{DatumOne}], Constr 1 []]],
            {AdaFee}, {MintValue}, {Certificates}, Map [({KeyStake}, I 17), ({ScriptStake}, I 13)],
            {Validity}, {Signers}, Map [(Constr 1 [{FirstOutref}], I 10), (Constr 0 [B #{PolicyHex}], I 11), (Constr 3 [Constr 2 [{KeyStake}, B #{Pool}]], I 12), (Constr 2 [{ScriptStake}], I 13)],
            Map [(B #{DatumTwo}, I 2), (B #{DatumOne}, I 1)], Constr 0 [B #{id}]]
            """.Replace("\n", " ", StringComparison.Ordinal), Show(view));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void LegacyArgumentsFollowThePurpose(int tag)
    {
        string purpose = tag switch
        {
            0 => $"Constr 1 [{FirstOutref}]",
            1 => $"Constr 0 [B #{PolicyHex}]",
            2 => $"Constr 3 [Constr 2 [{KeyStake}, B #{Pool}]]",
            _ => $"Constr 2 [{ScriptStake}]"
        };
        string leading = tag == 0 ? "I 42, " : "";
        Assert.Equal($"List [{leading}I {10 + tag}, Constr 0 [I 99, {purpose}]]", Show(LegacyView(2, out _, tag)));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void APv11RedeemerListKeepsOnlyTheLastEntryForAPointer(int language)
    {
        TransactionBuilder builder = RepeatedPointerMint(language);
        byte[] wire = CborSerializer.Serialize(builder.BuildWitnessSet());
        PostAlonzoTransactionWitnessSet witnesses = PostAlonzoTransactionWitnessSet.Read(wire);
        RedeemerList list = Assert.IsType<RedeemerList>(witnesses.Redeemers?.Value);
        Assert.Collection(list.Value, entry => Assert.Equal((1, 0UL), (entry.Tag, entry.Index)),
            entry => Assert.Equal((1, 0UL), (entry.Tag, entry.Index)));
        EvaluationResult result = Assert.Single(ScriptContextBuilder.EvaluateTx(builder.BuildBody(), witnesses, [Funds], SlotNetworkConfig.Preview,
            fixture.Pp(fixture.Row("F07")).CostModelsForScriptLanguage, protocolVersion: 11));
        CheckResult(result, 0);
        Assert.Equal(wire, CborSerializer.Serialize(witnesses));
    }

    [Fact]
    public void EvaluateWritesBackOnlyTheWinningListRedeemerAndItsBudget()
    {
        ProtocolParams parameters = fixture.Pp(fixture.Row("F07"));
        foreach (bool unitsAlreadyMatch in new[] { false, true })
        {
            TransactionBuilder builder = RepeatedPointerMint(2);
            builder.ProtocolParams = parameters;
            EvaluationResult expected = Assert.Single(Evaluate(builder, [Funds]));
            if (unitsAlreadyMatch)
            {
                RedeemerList before = Assert.IsType<RedeemerList>(builder.Redeemers?.Value);
                RedeemerEntry winner = before.Value[^1];
                _ = builder.SetRedeemers(RedeemerList.Create([before.Value[0], RedeemerEntry.Create(winner.Tag, winner.Index, winner.Data,
                    ExUnits.Create(expected.ExUnits.Mem, expected.ExUnits.Steps))]));
            }

            RedeemerList updated = Assert.IsType<RedeemerList>(builder.Evaluate([Funds], SlotNetworkConfig.Preview).BuildWitnessSet().Redeemers?.Value);
            RedeemerEntry actual = Assert.Single(updated.Value);
            Assert.Equal((1, 0UL), (actual.Tag, actual.Index));
            Assert.Equal("I 2", Show(ScriptContextBuilder.CodecPlutusDataToVm(actual.Data)));
            Assert.Equal((expected.ExUnits.Mem, expected.ExUnits.Steps), (actual.ExUnits.Mem, actual.ExUnits.Steps));
        }
    }

    private static TransactionBuilder RepeatedPointerMint(int language)
    {
        string redeemer = language == 2 ? "red" : Field("ctx", 1);
        string entries = $"[ (builtin unMapData) {Field(Field("ctx", 0), 9)} ]";
        string pair = $"[ (force (builtin headList)) {entries} ]";
        Script policy = Probe(language, language == 2 ? "red ctx" : "ctx", EqualsData(redeemer, Data("I 2")),
            $"[ (force (builtin nullList)) {Drop(entries, 1)} ]",
            EqualsData($"[ (force (force (builtin sndPair))) {pair} ]", Data("I 2")));
        return Mint(policy).SetRedeemers(RedeemerWire((1, 0, PlutusInt.Create(1)), (1, 0, PlutusInt.Create(2))));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void AnIndefiniteNativeReferenceHasItsScriptHash(int language)
    {
        NativeScript native = ScriptPubKey.Create(new KeyHash(new byte[28]));
        string references = Field(Field("ctx", 0), 1);
        string input = $"[ (force (builtin headList)) [ (builtin unListData) {references} ] ]";
        Script policy = Probe(language, language == 2 ? "red ctx" : "ctx",
            EqualsData(Field(Field(input, 1), 3), Data($"Constr 0 [B #{native.HashHex()}]")));
        TransactionBuilder builder = Mint(policy).AddReferenceInput(Reference.Outref);
        _ = Assert.Single(Evaluate(builder, [Funds, IndefiniteReference(MultiSigScript.Create(native))]));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void AnIndefinitePlutusReferenceResolvesTheUnwitnessedMintingPolicy(int language)
    {
        Script policy = Probe(language, language == 2 ? "red ctx" : "ctx");
        TransactionBuilder builder = new TransactionBuilder().AddInput(Funds.Outref).SetFee(Fee).AddReferenceInput(Reference.Outref)
            .AddMint(PolicyId.Parse(policy.HashHex()), "00", 1).SetRedeemers(RedeemerWire((1, 0, PlutusInt.Create(9))));
        CheckResult(Assert.Single(Evaluate(builder, [Funds, IndefiniteReference(policy)])), 0);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void AReferenceScriptOutsideTheBodyResolvesNoPolicy(int language)
    {
        Script policy = Probe(language, language == 2 ? "red ctx" : "ctx");
        TransactionBuilder builder = new TransactionBuilder().AddInput(Funds.Outref).SetFee(Fee)
            .AddMint(PolicyId.Parse(policy.HashHex()), "00", 1).SetRedeemers(RedeemerWire((1, 0, PlutusInt.Create(9))));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(builder, [Funds, IndefiniteReference(policy)]));
        Assert.Equal("Minting script not found: " + policy.HashHex().ToUpperInvariant(), error.Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AByronAdapterReferenceInputIsRefused(int language)
    {
        JsonElement row = fixture.Row("F01b");
        using JsonDocument entries = JsonDocument.Parse(fixture.Vectors.Bytes(Text(row, "utxo")));
        ByronAddress address = ByronAddress.FromBase58(Text(entries.RootElement.EnumerateObject().Single().Value, "address"));
        ResolvedInput reference = new(Reference.Outref, ByronTxOut.Create(address, 5_000_000));
        TransactionBuilder builder = Mint(Probe(language, language == 2 ? "red ctx" : "ctx")).AddReferenceInput(reference.Outref);
        NotSupportedException error = Assert.Throws<NotSupportedException>(() => Evaluate(builder, [Funds, reference]));
        Assert.Contains("Byron address", error.Message, StringComparison.Ordinal);
        Assert.Null(error.InnerException);
    }

    private static ResolvedInput IndefiniteReference(Script script)
    {
        byte[] envelope = CborSerializer.Serialize(script);
        Assert.Equal(0x82, envelope[0]);
        return new(Reference.Outref, PostAlonzoTransactionOutput.Create(new AddressBytes(PayAddress), Reference.Output.Amount,
            scriptRef: new CborEncodedValue((byte[])[0x9f, .. envelope.AsSpan(1), 0xff])));
    }

    private static UplcData LegacyView(int language, out string id, int? argumentTag = null)
    {
        PoolId pool = PoolId.Parse(Pool);
        RewardAccount keyReward = new((byte[])[0xe0, .. Convert.FromHexString(new string('8', 56))]);
        RewardAccount scriptReward = new((byte[])[0xf0, .. Convert.FromHexString(new string('7', 56))]);
        Credential key = Credential.Create(0, new Hash28(keyReward.Value.Span[1..]));
        Credential script = Credential.Create(1, new Hash28(scriptReward.Value.Span[1..]));
        ResolvedInput later = new(TransactionInput.Create(TxId.Parse(new string('c', 64)), 1), Funds.Output);
        ResolvedInput reference = new(Reference.Outref, PostAlonzoTransactionOutput.Create(new AddressBytes(PayAddress), Funds.Output.Amount, InlineDatumOption.From(Datum)));
        TransactionBuilder builder = new TransactionBuilder().AddInput(later.Outref).AddInput(Funds.Outref).SetFee(Fee).SetValidFrom(2)
            .AddOutput(PostAlonzoTransactionOutput.Create(new AddressBytes(PayAddress), LovelaceWithMultiAsset.Create(3_000_000, TestScripts.OneToken(PolicyHex)),
                DatumHashOption.Create(new DatumHash(Convert.FromHexString(DatumOne)))))
            .AddMint(PolicyId.Parse(PolicyHex), "00", 1).AddWithdrawal(Hex(scriptReward.Value), 13).AddWithdrawal(Hex(keyReward.Value), 17)
            .AddCertificate(StakeRegistration.Create(key)).AddCertificate(RegCert.Create(script, 300))
            .AddCertificate(StakeDeregistration.Create(key)).AddCertificate(UnRegCert.Create(script, 400))
            .AddCertificate(StakeDelegation.Create(key, pool))
            .AddCertificate(PoolRegistration.Create(pool, Hash32.Parse(new string('6', 64)), 0, 0, new CborRationalNumber(0, 1),
                keyReward, CborList.Create<KeyHash>([]), CborList.Create<Relay>([]), null))
            .AddCertificate(PoolRetirement.Create(pool, 11)).AddRequiredSigner(KeyHash.Parse(new string('4', 56))).AddRequiredSigner(KeyHash.Parse(new string('3', 56)))
            .AddPlutusData(PlutusInt.Create(1)).AddPlutusData(PlutusInt.Create(2));
        if (language == 2)
        {
            _ = builder.AddReferenceInput(reference.Outref).SetRedeemers(RedeemerWire((3, 0, PlutusInt.Create(13)), (1, 0, PlutusInt.Create(11)),
                (2, 4, PlutusInt.Create(12)), (0, 0, PlutusInt.Create(10))));
        }
        ConwayTransactionBody body = builder.BuildBody();
        PostAlonzoTransactionWitnessSet witnesses = builder.BuildWitnessSet();
        id = Hex(((TransactionBody)body).Hash.ToArray());
        List<(TransactionInput, TransactionOutput)> inputs = [(Funds.Outref, Funds.Output), (later.Outref, later.Output)];
        List<(PolicyId, TokenBundleMint)> mint = [.. body.Mint!.Value.Value.Select(pair => (pair.Key, pair.Value))];
        List<Certificate> certificates = [.. body.Certificates!.Value];
        List<(RewardAccount, ulong)> withdrawals = [(scriptReward, 13), (keyReward, 17)];
        List<RedeemerInfo> redeemers = ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers);
        return argumentTag is { } tag
            ? new UplcDataList([.. ScriptContextBuilder.LegacyArguments(language, new UplcDataInteger(99), redeemers.Single(r => r.Tag == tag), new UplcDataInteger(42),
                inputs, mint, certificates, withdrawals)])
            : ScriptContextBuilder.BuildLegacyTxInfo(language, body, witnesses, [later, reference, Funds], SlotNetworkConfig.Preview,
                inputs, mint, certificates, withdrawals, redeemers);
    }

    private IReadOnlyList<EvaluationResult> Evaluate(TransactionBuilder builder, IReadOnlyList<ResolvedInput> inputs, int protocolVersion = 11) =>
        ScriptContextBuilder.EvaluateTx(builder.BuildBody(), builder.BuildWitnessSet(), inputs, SlotNetworkConfig.Preview,
            fixture.Pp(fixture.Row("F07")).CostModelsForScriptLanguage, protocolVersion);

    private List<ResolvedInput> CliInputs(JsonElement row)
    {
        List<ResolvedInput> inputs = [.. fixture.Inputs(row)];
        PostMaryTransaction tx = fixture.Tx(row);
        string spend = Outref(tx.Body.Inputs.Single());
        using JsonDocument entries = JsonDocument.Parse(fixture.Vectors.Bytes(Text(row, "utxo")));
        JsonProperty withDatum = Assert.Single(entries.RootElement.EnumerateObject(), entry =>
            entry.Value.GetProperty("datumhash").ValueKind == JsonValueKind.String || (entry.Value.TryGetProperty("inlineDatumRaw", out JsonElement rawDatum) && rawDatum.ValueKind == JsonValueKind.String));
        Assert.Equal(spend, withDatum.Name);
        ResolvedInput input = inputs.Single(input => Outref(input.Outref) == spend);
        string? hash = withDatum.Value.GetProperty("datumhash").GetString();
        string? raw = withDatum.Value.TryGetProperty("inlineDatumRaw", out JsonElement inline) ? inline.GetString() : null;
        DatumOption datum = hash is not null ? DatumHashOption.Create(new DatumHash(Convert.FromHexString(hash))) : InlineDatumOption.Create(new CborEncodedValue(Convert.FromHexString(raw!)));
        PostAlonzoTransactionOutput output = PostAlonzoTransactionOutput.Create(new AddressBytes(input.Output.Address), input.Output.Amount, datum,
            scriptRef: Assert.IsType<PostAlonzoTransactionOutput>(input.Output.Value).ScriptRef);
        inputs[inputs.IndexOf(input)] = new(input.Outref, output);
        if (hash is not null)
        {
            Assert.Equal(hash, Assert.IsType<DatumHashOption>(output.Datum?.Value).DatumHash.ToString());
            Assert.Null(((TransactionOutput)output).InlineDatumRaw);
            PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value);
            Assert.Equal(hash, Hex(HashUtil.Blake2b256(CborSerializer.Serialize(Assert.Single(witnesses.PlutusDataSet!.Value)))));
        }
        else
        {
            Assert.Equal("182a", Hex(Assert.IsType<InlineDatumOption>(output.Datum?.Value).Data.Value));
        }
        return inputs;
    }

    private const string Hash0 = "00000000000000000000000000000000000000000000000000000000";
    private const string Hash1 = "00000000000000000000000000000000000000000000000000000001";
    private const string HashA = "0000000000000000000000000000000000000000000000000000000a";
    private const string SparseParameters = "Map [(I 0, I 4), (I 11, List [I 1, I 2]), (I 20, List [I 3, I 5])]";
    private const string FullParameters = "Map [(I 0, I 1), (I 1, I 2), (I 2, I 3), (I 3, I 4), (I 4, I 5), (I 5, I 6), (I 6, I 7), (I 7, I 8), (I 8, I 9), "
        + "(I 9, List [I 3, I 10]), (I 10, List [I 1, I 5]), (I 11, List [I 3, I 4]), (I 16, I 10), (I 17, I 11), "
        + "(I 18, Map [(I 0, List [I -17]), (I 1, List [I 18, I 19]), (I 2, List [I 20, I 21, I 22])]), "
        + "(I 19, List [List [I 577, I 10000], List [I 721, I 10000000]]), (I 20, List [I 14000000, I 10000000000]), (I 21, List [I 62000000, I 20000000000]), "
        + "(I 22, I 12), (I 23, I 13), (I 24, I 14), (I 25, List [List [I 1, I 2], List [I 2, I 3], List [I 3, I 5], List [I 4, I 7], List [I 5, I 9]]), "
        + "(I 26, List [List [I 1, I 3], List [I 2, I 5], List [I 3, I 7], List [I 4, I 9], List [I 5, I 11], List [I 6, I 13], "
        + "List [I 7, I 15], List [I 8, I 17], List [I 9, I 19], List [I 10, I 21]]), (I 27, I 15), (I 28, I 16), (I 29, I 17), "
        + "(I 30, I 18), (I 31, I 19), (I 32, I 20), (I 33, List [I 2, I 3])]";

    private static readonly Anchor GovAnchor = Anchor.Create("https://example.invalid", new Hash32(new byte[32]));

    private static ProposalProcedure Proposal(GovAction action, bool scriptAccount = false) => ProposalProcedure.Create(7,
        new RewardAccount(Convert.FromHexString((scriptAccount ? "f0" : "e0") + Hash0)), action, GovAnchor);

    private static ConwayProtocolParamUpdate SparseUpdate() => ConwayProtocolParamUpdate.Create(
        minFeeA: 4, treasuryGrowthRate: new CborRationalNumber(2, 4), maxTxExUnits: ExUnits.Create(3, 5));

    private static ConwayProtocolParamUpdate FullUpdate() => ConwayProtocolParamUpdate.Create(
        minFeeA: 1, minFeeB: 2, maxBlockBodySize: 3, maxTransactionSize: 4, maxBlockHeaderSize: 5, keyDeposit: 6, poolDeposit: 7, maxEpoch: 8, nOpt: 9,
        poolPledgeInfluence: new(6, 20), expansionRate: new(2, 10), treasuryGrowthRate: new(6, 8), minPoolCost: 10, adaPerUtxoByte: 11,
        costModels: new(CborList.Create<long>([-17]), CborList.Create<long>([18, 19]), CborList.Create<long>([20, 21, 22])),
        executionCosts: ExUnitPrices.Create(new(577, 10000), new(721, 10000000)),
        maxTxExUnits: ExUnits.Create(14000000, 10000000000), maxBlockExUnits: ExUnits.Create(62000000, 20000000000),
        maxValueSize: 12, collateralPercentage: 13, maxCollateralInputs: 14,
        poolVotingThresholds: PoolVotingThresholds.Create(new(1, 2), new(2, 3), new(3, 5), new(4, 7), new(5, 9)),
        dRepVotingThresholds: DRepVotingThresholds.Create(new(1, 3), new(2, 5), new(3, 7), new(4, 9), new(5, 11), new(6, 13), new(7, 15), new(8, 17), new(9, 19), new(10, 21)),
        minCommitteeSize: 15, committeeTermLimit: 16, govActionLifetime: 17, govActionDeposit: 18, dRepDeposit: 19, dRepInactivityPeriod: 20,
        minFeeRefScriptCostPerByte: new(4, 6));

    private static VotingProcedures Votes(params (int Tag, string Hash)[] voters) => new(voters.ToDictionary(
        v => Voter.Create(v.Tag, Hash28.Parse(v.Hash)), _ => new GovActionIdVotingProcedure(new()
        { [GovActionId.Create(new TxId(new byte[32]), 1)] = VotingProcedure.Create(1, null) })));

    private static (TransactionBuilder Builder, Script A, Script B, List<Voter> Voters) Voting(bool swap)
    {
        Script a = VoterProbe(0), b = VoterProbe(1);
        VotingProcedures votes = Votes((4, HashA), (2, Hash1), (3, b.HashHex()), (0, Hash0), (1, a.HashHex()));
        int[] ledgerOrder = [1, 0, 3, 2, 4];
        List<Voter> ordered = [.. ledgerOrder.Select(tag => votes.Value.Keys.Single(v => v.Tag == tag))];
        ulong first = (ulong)ordered.FindIndex(v => v.Tag == 1), second = (ulong)ordered.FindIndex(v => v.Tag == 3);
        TransactionBuilder builder = new TransactionBuilder().SetFee(Fee).SetVotingProcedures(votes).AddPlutusScript(a).AddPlutusScript(b)
            .SetRedeemers(RedeemerWire((4, first, PlutusBoundedBytes.Create((swap ? b : a).Hash().ToArray())),
                (4, second, PlutusBoundedBytes.Create((swap ? a : b).Hash().ToArray()))));
        return (builder, a, b, ordered);

        static Script VoterProbe(int voterTag) => Probe(3, "ctx", [("purpose", Field("ctx", 2)), ("voter", Field("purpose", 0)), ("cred", Field("voter", 0))],
            HasTag("purpose", 4), HasTag("voter", voterTag), HasTag("cred", 1), EqualsData(Field("cred", 0), Field("ctx", 1)));
    }

    private static (TransactionBuilder Builder, Script Probe, List<ProposalProcedure> Proposals) Proposing(string action, bool mismatch)
    {
        bool parameters = action == "parameter change";
        List<string> checks = [HasTag("purpose", 5), EqualsData(Field("purpose", 0), Data("I 1")), EqualsData(Field("proposal", 0), Data("I 7")),
            EqualsData(Field("proposal", 1), Data($"Constr 0 [B #{Hash0}]")),
            EqualsData(Field("action", parameters ? 2 : 1), $"[ [ (builtin constrData) (con integer 0) ] [ [ (force (builtin mkCons)) {Field("ctx", 1)} ] [ (builtin mkNilData) (con unit ()) ] ] ]")];
        if (parameters) { checks.Add(EqualsData(Field("action", 1), Data(SparseParameters))); }
        Script probe = Probe(3, "ctx", [("purpose", Field("ctx", 2)), ("proposal", Field("purpose", 1)), ("action", Field("proposal", 2))], [.. checks]);
        GovAction governed = parameters ? ParameterChangeAction.Create(SparseUpdate(), null, probe.Hash())
            : TreasuryWithdrawalsAction.Create([], probe.Hash());
        List<ProposalProcedure> proposals = [Proposal(InfoAction.Create()), Proposal(governed)];
        TransactionBuilder builder = new TransactionBuilder().SetFee(Fee).AddPlutusScript(probe).AddProposalProcedure(proposals[0]).AddProposalProcedure(proposals[1])
            .SetRedeemers(RedeemerWire((5, 1, PlutusBoundedBytes.Create(mismatch ? Convert.FromHexString(Hash1) : probe.Hash().ToArray()))));
        return (builder, probe, proposals);
    }

    private static ExUnitsResult Direct(TransactionBuilder builder, Script probe, int tag, ulong index, List<Voter> voters, List<ProposalProcedure> proposals)
    {
        PostAlonzoTransactionWitnessSet witnesses = builder.BuildWitnessSet();
        RedeemerInfo redeemer = ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers).Single(r => (r.Tag, r.Index) == (tag, index));
        UplcData context = ScriptContextBuilder.BuildScriptContextV3(View(builder), redeemer, [], null,
            [], [], voters, proposals, DataLookupTable.FromTransaction(witnesses, []));
        CborReader envelope = new(probe.Bytes().Span);
        return Evaluator.EvaluateScript(envelope.ReadByteStringToArray(), [context], 3, 11);
    }

    private static TransactionBuilder Certifying(Script script, bool deposit) => new TransactionBuilder().SetFee(Fee).AddPlutusScript(script)
        .AddCertificate(UnRegCert.Create(Credential.Create(1, new Hash28(script.Hash().AsSpan())), 400))
        .SetRedeemers(RedeemerWire((2, 0, deposit ? PlutusConstr.Create(0, CborList.Create<CodecPlutusData>([PlutusInt.Create(400)])) : PlutusConstr.Create(1, CborList.Create<CodecPlutusData>([])))));

    private static UplcDataConstr View(TransactionBuilder builder, params ResolvedInput[] inputs) => Assert.IsType<UplcDataConstr>(
        ScriptContextBuilder.BuildTxInfoV3(builder.BuildBody(), builder.BuildWitnessSet(), inputs, null));

    private static UplcDataConstr ViewProposal(ProposalProcedure proposal) => Assert.IsType<UplcDataConstr>(Assert.Single(
        Assert.IsType<UplcDataList>(View(new TransactionBuilder().SetFee(Fee).AddProposalProcedure(proposal)).Fields[13]).Values));

    private static string HasTag(string data, int expected) => $"[ [ (builtin equalsInteger) {Tag(data)} ] (con integer {expected}) ]";

    private static TransactionBuilder Mint(Script policy) => new TransactionBuilder().AddInput(Funds.Outref).SetFee(Fee)
        .AddMint(PolicyId.Parse(policy.HashHex()), "00", 1, policy, PlutusInt.Create(9));

    private static (TransactionBuilder, ResolvedInput) Spend(Script script, DatumOption? option, CodecPlutusData? datum = null)
    {
        AddressBytes address = new((byte[])[0x70, .. Convert.FromHexString(script.HashHex())]);
        ResolvedInput input = new(Funds.Outref, PostAlonzoTransactionOutput.Create(address, Funds.Output.Amount, option));
        TransactionBuilder builder = new TransactionBuilder().AddInput(input.Outref).SetFee(Fee).AddPlutusScript(script)
            .SetRedeemers(RedeemerWire((0, 0, PlutusInt.Create(9))));
        if (datum is { } present)
        {
            _ = builder.AddPlutusData(present);
        }
        return (builder, input);
    }

    private static TransactionBuilder GovernanceMint(int language, string field)
    {
        TransactionBuilder builder = Mint(Probe(language, language == 3 ? "ctx" : "red ctx"));
        return field switch
        {
            "voting procedures" => builder.SetVotingProcedures(Votes((3, Hash0))),
            "proposal procedures" => builder.AddProposalProcedure(Proposal(TreasuryWithdrawalsAction.Create([], null))),
            "donation" => builder.SetDonation(1),
            "treasury value" => builder.SetTreasuryValue(5),
            "zero treasury value" => builder.SetTreasuryValue(0),
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
    }

    private static (TransactionBuilder, ResolvedInput[]) InlineMint(int language, string where)
    {
        PostAlonzoTransactionOutput inline = PostAlonzoTransactionOutput.Create(new AddressBytes(PayAddress), Funds.Output.Amount, InlineDatumOption.From(Datum));
        TransactionBuilder builder = Mint(Probe(language, "red ctx")).AddReferenceInput(Reference.Outref)
            .AddOutput(where is "output" or "all" ? inline : Funds.Output);
        return (builder, [where is "input" or "all" ? new(Funds.Outref, inline) : Funds,
            where is "reference input" or "all" ? new(Reference.Outref, inline) : Reference]);
    }

    private static UplcDataConstr V3Output(TransactionBuilder builder)
    {
        UplcDataConstr info = Assert.IsType<UplcDataConstr>(ScriptContextBuilder.BuildTxInfoV3(builder.BuildBody(), builder.BuildWitnessSet(), [], null));
        return Assert.IsType<UplcDataConstr>(Assert.Single(Assert.IsType<UplcDataList>(info.Fields[2]).Values));
    }

    private static ResolvedInput NativeReference(ResolvedInput input, NativeScript script) => new(input.Outref,
        PostAlonzoTransactionOutput.Create(new AddressBytes(input.Output.Address), input.Output.Amount,
            scriptRef: new CborEncodedValue(CborSerializer.Serialize(MultiSigScript.Create(script)))));

    private static (TransactionBuilder, ulong First, ulong Second) MixedMint(int first, int second, bool swap)
    {
        Script a = PolicyProbe(first);
        Script b = PolicyProbe(second);
        string aPolicy = a.HashHex();
        string bPolicy = b.HashHex();
        ulong aIndex = string.CompareOrdinal(aPolicy, bPolicy) < 0 ? 0UL : 1UL;
        ulong bIndex = 1 - aIndex;
        CodecPlutusData aRed = PlutusBoundedBytes.Create(Convert.FromHexString(aPolicy));
        CodecPlutusData bRed = PlutusBoundedBytes.Create(Convert.FromHexString(bPolicy));
        TransactionBuilder builder = Mint(a).AddMint(PolicyId.Parse(bPolicy), "00", 1, b, bRed)
            .SetRedeemers(RedeemerWire((1, aIndex, swap ? bRed : aRed), (1, bIndex, swap ? aRed : bRed)));
        return (builder, aIndex, bIndex);

        static Script PolicyProbe(int language) => Probe(language, language == 3 ? "ctx" : "red ctx",
            EqualsData(Field(Field("ctx", 0), language == 1 ? 2 : 3), Data(language == 3 ? "I 200000" : AdaFee)),
            EqualsData(Field(Field("ctx", language == 3 ? 2 : 1), 0), language == 3 ? Field("ctx", 1) : "red"),
            $"[ [ (builtin equalsInteger) {Tag(Field("ctx", language == 3 ? 2 : 1))} ] (con integer 0) ]");
    }

    private static void CheckResult(EvaluationResult result, ulong index, int tag = 1)
    {
        Assert.Equal((tag, index), (result.RedeemerTag, result.Index));
        Assert.True(result.ExUnits.Mem > 0 && result.ExUnits.Steps > 0);
    }

    private static RedeemerList RedeemerWire(params (int Tag, ulong Index, CodecPlutusData Data)[] entries) =>
        RedeemerList.Create([.. entries.Select(entry => RedeemerEntry.Create(entry.Tag, entry.Index, entry.Data, ExUnits.Create(0, 0)))]);

    private static Script Probe(int language, string parameters, params string[] checks) => Probe(language, parameters, [], checks);

    private static Script Probe(int language, string parameters, (string Name, string Value)[] bindings, params string[] checks)
    {
        string body = "(con unit ())";
        foreach (string check in checks.Reverse())
        {
            body = $"(force [ [ [ (force (builtin ifThenElse)) {check} ] (delay {body}) ] (delay (error)) ])";
        }
        foreach ((string name, string value) in bindings.Reverse()) { body = $"[ (lam {name} {body}) {value} ]"; }
        foreach (string parameter in parameters.Split(' ').Reverse())
        {
            body = $"(lam {parameter} {body})";
        }
        byte[] wrapped = TestScripts.Wrap($"(program 1.0.0 {body})");
        return language switch
        {
            1 => PlutusV1Script.Create(wrapped),
            2 => PlutusV2Script.Create(wrapped),
            _ => PlutusV3Script.Create(wrapped)
        };
    }

    private static string Data(string value) => $"(con data ({value}))";
    private static string EqualsData(string left, string right) => $"[ [ (builtin equalsData) {left} ] {right} ]";
    private static string Tag(string data) => $"[ (force (force (builtin fstPair))) [ (builtin unConstrData) {data} ] ]";
    private static string Fields(string data) => $"[ (force (force (builtin sndPair))) [ (builtin unConstrData) {data} ] ]";
    private static string Field(string data, int index) => $"[ (force (builtin headList)) {Drop(Fields(data), index)} ]";
    private static string Drop(string fields, int index) => index == 0 ? fields : $"[ (force (builtin tailList)) {Drop(fields, index - 1)} ]";

    private delegate UplcDataByteString CopyBytesCall(ReadOnlySpan<byte> value);

    private delegate UplcDataByteString BytesCall(ReadOnlyMemory<byte> value);

    /// <summary>A typed id put into a script context costs one array of its bytes over a wrapped slice, and nothing else.</summary>
    [Fact]
    public void ACopiedIdCostsExactlyOneArray()
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        CopyBytesCall copy = typeof(ScriptContextBuilder).GetMethod("CopyBytes", flags)!.CreateDelegate<CopyBytesCall>();
        BytesCall wrap = typeof(ScriptContextBuilder).GetMethod("Bytes", flags)!.CreateDelegate<BytesCall>();
        TxId transaction = TxId.Parse(new string('a', 64));
        PolicyId policy = PolicyId.Parse(new string('b', 56));
        ReadOnlyMemory<byte> slice = new byte[32];
        long wrapped = AllocatedPerCall(() => wrap(slice));
        Assert.Equal(56, AllocatedPerCall(() => copy(transaction.AsSpan())) - wrapped);
        Assert.Equal(56, AllocatedPerCall(() => copy(policy.AsSpan())) - wrapped);
    }

    private static long AllocatedPerCall(Action call)
    {
        for (int i = 0; i < 256; i++) { call(); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) { call(); }
        return (GC.GetAllocatedBytesForCurrentThread() - before) / 1000;
    }

    private static string Outref(TransactionInput input) => $"{input.TransactionId}#{input.Index}";
    private static string Hex(ReadOnlyMemory<byte> bytes) => Convert.ToHexStringLower(bytes.Span);

    private static string Show(UplcData data) => data switch
    {
        UplcDataInteger integer => $"I {integer.Value}",
        UplcDataByteString bytes => $"B #{Hex(bytes.Value)}",
        UplcDataConstr constructor => $"Constr {constructor.Tag} [{string.Join(", ", constructor.Fields.Select(Show))}]",
        UplcDataList list => $"List [{string.Join(", ", list.Values.Select(Show))}]",
        UplcDataMap map => $"Map [{string.Join(", ", map.Entries.Select(pair => $"({Show(pair.Key)}, {Show(pair.Value)})"))}]",
        _ => throw new ArgumentOutOfRangeException(nameof(data))
    };
}
