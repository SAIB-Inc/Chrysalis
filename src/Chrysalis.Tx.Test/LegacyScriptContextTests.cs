using System.Text.Json;
using Chrysalis.Codec.Extensions.Cardano.Core.Byron;
using Chrysalis.Codec.Extensions.Cardano.Core.Common;
using Chrysalis.Codec.Extensions.Cardano.Core.Transaction;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.Cek;
using Chrysalis.Plutus.Types;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Fees;
using Chrysalis.Wallet.Models.Enums;
using Chrysalis.Wallet.Utils;
using Xunit;
using CodecPlutusData = Chrysalis.Codec.Types.Cardano.Core.Common.PlutusData;
using PlutusData = Chrysalis.Plutus.Types.PlutusData;
using static Chrysalis.Tx.Test.Cli.CliVectors;

namespace Chrysalis.Tx.Test;

public sealed class LegacyScriptContextTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    private static readonly byte[] PayAddress = [0x60, .. new byte[28]];
    private static readonly ResolvedInput Funds = new(TransactionInput.Create(new byte[32], 7),
        PostAlonzoTransactionOutput.Create(new Address(PayAddress), Lovelace.Create(5_000_000)));
    private static readonly ResolvedInput Reference = new(TransactionInput.Create(Enumerable.Repeat((byte)1, 32).ToArray(), 2), Funds.Output);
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
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses);
        RedeemerInfo declared = Assert.Single(ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers));
        EvaluationResult actual = Assert.Single(ScriptContextBuilder.EvaluateTx(Assert.IsType<ConwayTransactionBody>(tx.Body),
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
        string purpose = $"Constr 1 [Constr 0 [Constr 0 [B #{Hex(Funds.Outref.TransactionId)}], I 7]]";
        Script probe = Probe(language, "datum red ctx", EqualsData("datum", Data("I 42")), EqualsData("red", Data("I 9")),
            EqualsData(Field("ctx", 1), Data(purpose)));
        DatumOption option = language == 1 ? DatumHashOption.Create(0, DatumHash) : DatumOptionExtensions.InlineDatumFrom(Datum);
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
    public void ASpendWithoutItsDatumIsRefused(int language, string how)
    {
        (TransactionBuilder builder, ResolvedInput input) = Spend(Probe(language, "datum red ctx"),
            how == "none" ? null : DatumHashOption.Create(0, DatumHash), how == "mismatched" ? PlutusInt.Create(41) : null);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(builder, [input]));
        Assert.Null(error.InnerException);
        Assert.Contains($"Plutus V{language}", error.Message, StringComparison.Ordinal);
        Assert.Contains($"{Hex(input.Outref.TransactionId)}#{input.Outref.Index}", error.Message, StringComparison.Ordinal);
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
        Assert.Contains(where switch { "input" => $"input {Hex(Funds.Outref.TransactionId)}#7", "reference input" => "reference input", _ => "output" }, error.Message, StringComparison.Ordinal);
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
            .AddCertificate(VoteDelegCert.Create(9, Credential.Create(0, new byte[28]), Abstain.Create(2)));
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
        Address byron = new(CborSerializer.Serialize(ByronAddressExtensions.FromBase58(Text(entries.RootElement.EnumerateObject().Single().Value, "address"))));
        TransactionBuilder builder = Mint(Probe(language, language == 3 ? "ctx" : "red ctx")).AddOutput(PostAlonzoTransactionOutput.Create(byron, Lovelace.Create(1)));
        Assert.Contains("Byron address", Assert.Throws<NotSupportedException>(() => Evaluate(builder, [Funds])).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APointerAddressHasItsThreeNumbers()
    {
        byte[] pointer = [0x40, .. new byte[28], 0x81, 0x02, 3, 4];
        PlutusDataConstr output = V3Output(new TransactionBuilder().AddOutput(pointer, Lovelace.Create(1)));
        Assert.Equal($"Constr 0 [Constr 0 [B #{new string('0', 56)}], Constr 0 [Constr 1 [I 130, I 3, I 4]]]", Show(output.Fields[0]));
    }

    [Fact]
    public void AZeroLovelaceValueKeepsItsAdaEntry()
    {
        PlutusDataConstr output = V3Output(new TransactionBuilder().AddOutput(PayAddress,
            LovelaceWithMultiAsset.Create(0, TestScripts.OneToken(new string('1', 56)))));
        (PlutusData key, PlutusData value) = Assert.IsType<PlutusDataMap>(output.Fields[1]).Entries[0];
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
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(seed.Witnesses);
        RedeemerInfo declared = Assert.Single(ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers));
        List<ResolvedInput> inputs = CliInputs(row);
        ResolvedInput spend = inputs.Single(input => Outref(input.Outref) == Outref(seed.Body.Inputs().Single()));
        ResolvedInput collateral = inputs.Single(input => Outref(input.Outref) == Outref(seed.Body.Collateral()!.Single()));
        string pay = CliSnapshotProvider.Bech32(collateral.Output);
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(fixture.Pp(row), inputs, NetworkType.Preview))
            .PayLovelace(pay, 2_000_000).SetChangeAddress(pay).ProvideCollateral([collateral]);
        CodecPlutusData redeemer = CborSerializer.Deserialize<CodecPlutusData>(declared.DataCbor);
        if (id == "F07")
        {
            _ = builder.AddInput(spend, redeemer, Assert.Single(witnesses.PlutusDataSet!.Value))
                .ProvideScript(PlutusV1Script.Create(1, Assert.Single(witnesses.PlutusV1Scripts!.Value)));
        }
        else
        {
            ResolvedInput reference = inputs.Single(input => Outref(input.Outref) == Outref(seed.Body.ReferenceInputs()!.Single()));
            _ = builder.AddInput(spend, redeemer).AddReferenceInput(reference)
                .ProvideScript(PlutusV2Script.Create(2, Assert.Single(witnesses.PlutusV2Scripts!.Value)));
        }
        PostMaryTransaction tx = await builder.Complete();
        RedeemerInfo actual = Assert.Single(ScriptContextBuilder.ExtractRedeemers(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses).Redeemers));
        Assert.Equal((declared.ExUnitsMem, declared.ExUnitsSteps), (actual.ExUnitsMem, actual.ExUnitsSteps));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ANativeReferenceScriptIsNotReadAsPlutus(int language)
    {
        NativeScript native = ScriptPubKey.Create(0, new byte[28]);
        string address = $"Constr 0 [Constr 0 [B #{new string('0', 56)}], Constr 1 []]";
        string amount = "Map [(B #, Map [(B #, I 5000000)])]";
        string expected = language == 1
            ? $"List [Constr 0 [Constr 0 [Constr 0 [B #{Hex(Funds.Outref.TransactionId)}], I 7], Constr 0 [{address}, {amount}, Constr 1 []]]]"
            : $"List [Constr 0 [Constr 0 [{(language == 2 ? $"Constr 0 [B #{Hex(Reference.Outref.TransactionId)}]" : $"B #{Hex(Reference.Outref.TransactionId)}")}, I 2], Constr 0 [{address}, {amount}, Constr 0 [], Constr 0 [B #{native.HashHex()}]]]]";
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
    [InlineData(1, 5UL, "Mint redeemer index out of range")]
    [InlineData(4, 0UL, "Unsupported redeemer tag: 4")]
    public void TheRedeemerBeingEvaluatedIsRefusedByFindScript(int tag, ulong index, string expected)
    {
        TransactionBuilder builder = Mint(Probe(2, "red ctx")).SetRedeemers(RedeemerWire((tag, index, PlutusInt.Create(0))));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Evaluate(builder, [Funds]));
        Assert.Null(error.InnerException);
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
        Assert.Equal("Spend redeemer index out of range", error.Message);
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
        PlutusData view = LegacyView(1, out string id);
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
        PlutusData view = LegacyView(2, out string id);
        Assert.Equal($"""
            Constr 0 [List [Constr 0 [{FirstOutref}, Constr 0 [{LegacyAddress}, {FiveAda}, Constr 0 [], Constr 1 []]], Constr 0 [{SecondOutref}, Constr 0 [{LegacyAddress}, {FiveAda}, Constr 0 [], Constr 1 []]]],
            List [Constr 0 [Constr 0 [Constr 0 [B #{Hex(Reference.Outref.TransactionId)}], I 2], Constr 0 [{LegacyAddress}, {FiveAda}, Constr 2 [I 42], Constr 1 []]]],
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
            builder.Pparams = parameters;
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
        NativeScript native = ScriptPubKey.Create(0, new byte[28]);
        string references = Field(Field("ctx", 0), 1);
        string input = $"[ (force (builtin headList)) [ (builtin unListData) {references} ] ]";
        Script policy = Probe(language, language == 2 ? "red ctx" : "ctx",
            EqualsData(Field(Field(input, 1), 3), Data($"Constr 0 [B #{native.HashHex()}]")));
        TransactionBuilder builder = Mint(policy).AddReferenceInput(Reference.Outref);
        _ = Assert.Single(Evaluate(builder, [Funds, IndefiniteReference(MultiSigScript.Create(0, native))]));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void AnIndefinitePlutusReferenceResolvesTheUnwitnessedMintingPolicy(int language)
    {
        Script policy = Probe(language, language == 2 ? "red ctx" : "ctx");
        TransactionBuilder builder = new TransactionBuilder().AddInput(Funds.Outref).SetFee(Fee).AddReferenceInput(Reference.Outref)
            .AddMint(policy.HashHex(), "00", 1).SetRedeemers(RedeemerWire((1, 0, PlutusInt.Create(9))));
        CheckResult(Assert.Single(Evaluate(builder, [Funds, IndefiniteReference(policy)])), 0);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void AByronAdapterReferenceInputIsRefused(int language)
    {
        JsonElement row = fixture.Row("F01b");
        using JsonDocument entries = JsonDocument.Parse(fixture.Vectors.Bytes(Text(row, "utxo")));
        ByronAddress address = ByronAddressExtensions.FromBase58(Text(entries.RootElement.EnumerateObject().Single().Value, "address"));
        ResolvedInput reference = new(Reference.Outref, new ByronTransactionOutputAdapter(ByronTxOut.Create(address, 5_000_000)));
        TransactionBuilder builder = Mint(Probe(language, language == 2 ? "red ctx" : "ctx")).AddReferenceInput(reference.Outref);
        NotSupportedException error = Assert.Throws<NotSupportedException>(() => Evaluate(builder, [Funds, reference]));
        Assert.Contains("Byron address", error.Message, StringComparison.Ordinal);
        Assert.Null(error.InnerException);
    }

    private static ResolvedInput IndefiniteReference(Script script)
    {
        byte[] envelope = CborSerializer.Serialize(script);
        Assert.Equal(0x82, envelope[0]);
        return new(Reference.Outref, PostAlonzoTransactionOutput.Create(new Address(PayAddress), Reference.Output.Amount(),
            scriptRef: new CborEncodedValue((byte[])[0x9f, .. envelope.AsSpan(1), 0xff])));
    }

    private static PlutusData LegacyView(int language, out string id, int? argumentTag = null)
    {
        byte[] pool = Convert.FromHexString(Pool);
        RewardAccount keyReward = new((byte[])[0xe0, .. Convert.FromHexString(new string('8', 56))]);
        RewardAccount scriptReward = new((byte[])[0xf0, .. Convert.FromHexString(new string('7', 56))]);
        Credential key = Credential.Create(0, keyReward.Value[1..]);
        Credential script = Credential.Create(1, scriptReward.Value[1..]);
        ResolvedInput later = new(TransactionInput.Create(Convert.FromHexString(new string('c', 64)), 1), Funds.Output);
        ResolvedInput reference = new(Reference.Outref, PostAlonzoTransactionOutput.Create(new Address(PayAddress), Funds.Output.Amount(), DatumOptionExtensions.InlineDatumFrom(Datum)));
        TransactionBuilder builder = new TransactionBuilder().AddInput(later.Outref).AddInput(Funds.Outref).SetFee(Fee).SetValidityIntervalStart(2)
            .AddOutput(PostAlonzoTransactionOutput.Create(new Address(PayAddress), LovelaceWithMultiAsset.Create(3_000_000, TestScripts.OneToken(PolicyHex)),
                DatumHashOption.Create(0, Convert.FromHexString(DatumOne))))
            .AddMint(PolicyHex, "00", 1).AddWithdrawal(Hex(scriptReward.Value), 13).AddWithdrawal(Hex(keyReward.Value), 17)
            .AddCertificate(StakeRegistration.Create(0, key)).AddCertificate(RegCert.Create(7, script, 300))
            .AddCertificate(StakeDeregistration.Create(1, key)).AddCertificate(UnRegCert.Create(8, script, 400))
            .AddCertificate(StakeDelegation.Create(2, key, pool))
            .AddCertificate(PoolRegistration.Create(3, pool, Convert.FromHexString(new string('6', 64)), 0, 0, new CborRationalNumber(0, 1),
                keyReward, CborList.Create<ReadOnlyMemory<byte>>([]), CborList.Create<Relay>([]), null))
            .AddCertificate(PoolRetirement.Create(4, pool, 11)).AddRequiredSigner(new string('4', 56)).AddRequiredSigner(new string('3', 56))
            .AddPlutusData(PlutusInt.Create(1)).AddPlutusData(PlutusInt.Create(2));
        if (language == 2)
        {
            _ = builder.AddReferenceInput(reference.Outref).SetRedeemers(RedeemerWire((3, 0, PlutusInt.Create(13)), (1, 0, PlutusInt.Create(11)),
                (2, 4, PlutusInt.Create(12)), (0, 0, PlutusInt.Create(10))));
        }
        ConwayTransactionBody body = builder.BuildBody();
        PostAlonzoTransactionWitnessSet witnesses = builder.BuildWitnessSet();
        id = Hex(Convert.FromHexString(body.Hash()));
        List<(TransactionInput, ITransactionOutput)> inputs = [(Funds.Outref, Funds.Output), (later.Outref, later.Output)];
        List<(ReadOnlyMemory<byte>, TokenBundleMint)> mint = [.. body.Mint!.Value.Value.Select(pair => (pair.Key, pair.Value))];
        List<Certificate> certificates = [.. body.Certificates!.Value];
        List<(RewardAccount, ulong)> withdrawals = [(scriptReward, 13), (keyReward, 17)];
        List<RedeemerInfo> redeemers = ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers);
        return argumentTag is { } tag
            ? new PlutusDataList([.. ScriptContextBuilder.LegacyArguments(language, new PlutusDataInteger(99), redeemers.Single(r => r.Tag == tag), new PlutusDataInteger(42),
                inputs, mint, certificates, withdrawals)])
            : ScriptContextBuilder.BuildLegacyTxInfo(language, body, witnesses, [later, reference, Funds], SlotNetworkConfig.Preview,
                inputs, mint, certificates, withdrawals, redeemers);
    }

    private IReadOnlyList<EvaluationResult> Evaluate(TransactionBuilder builder, IReadOnlyList<ResolvedInput> inputs) =>
        ScriptContextBuilder.EvaluateTx(builder.BuildBody(), builder.BuildWitnessSet(), inputs, SlotNetworkConfig.Preview,
            fixture.Pp(fixture.Row("F07")).CostModelsForScriptLanguage);

    private List<ResolvedInput> CliInputs(JsonElement row)
    {
        List<ResolvedInput> inputs = [.. fixture.Inputs(row)];
        PostMaryTransaction tx = fixture.Tx(row);
        string spend = Outref(tx.Body.Inputs().Single());
        using JsonDocument entries = JsonDocument.Parse(fixture.Vectors.Bytes(Text(row, "utxo")));
        JsonProperty withDatum = Assert.Single(entries.RootElement.EnumerateObject(), entry =>
            entry.Value.GetProperty("datumhash").ValueKind == JsonValueKind.String || (entry.Value.TryGetProperty("inlineDatumRaw", out JsonElement rawDatum) && rawDatum.ValueKind == JsonValueKind.String));
        Assert.Equal(spend, withDatum.Name);
        ResolvedInput input = inputs.Single(input => Outref(input.Outref) == spend);
        string? hash = withDatum.Value.GetProperty("datumhash").GetString();
        string? raw = withDatum.Value.TryGetProperty("inlineDatumRaw", out JsonElement inline) ? inline.GetString() : null;
        DatumOption datum = hash is not null ? DatumHashOption.Create(0, Convert.FromHexString(hash)) : InlineDatumOption.Create(1, new CborEncodedValue(Convert.FromHexString(raw!)));
        PostAlonzoTransactionOutput output = PostAlonzoTransactionOutput.Create(new Address(input.Output.Address()), input.Output.Amount(), datum,
            scriptRef: Assert.IsType<PostAlonzoTransactionOutput>(input.Output).ScriptRef);
        inputs[inputs.IndexOf(input)] = new(input.Outref, output);
        if (hash is not null)
        {
            Assert.Equal(hash, Hex(Assert.IsType<DatumHashOption>(output.Datum?.Value).DatumHash));
            Assert.Null(output.InlineDatumRaw());
            PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses);
            Assert.Equal(hash, Hex(HashUtil.Blake2b256(CborSerializer.Serialize(Assert.Single(witnesses.PlutusDataSet!.Value)))));
        }
        else
        {
            Assert.Equal("182a", Hex(Assert.IsType<InlineDatumOption>(output.Datum?.Value).Data.Value));
        }
        return inputs;
    }

    private static TransactionBuilder Mint(Script policy) => new TransactionBuilder().AddInput(Funds.Outref).SetFee(Fee)
        .AddMint(policy.HashHex(), "00", 1, policy, PlutusInt.Create(9));

    private static (TransactionBuilder, ResolvedInput) Spend(Script script, DatumOption? option, CodecPlutusData? datum = null)
    {
        Address address = new((byte[])[0x70, .. Convert.FromHexString(script.HashHex())]);
        ResolvedInput input = new(Funds.Outref, PostAlonzoTransactionOutput.Create(address, Funds.Output.Amount(), option));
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
            "voting procedures" => builder.SetVotingProcedures(new(new Dictionary<Voter, GovActionIdVotingProcedure>
            {
                [Voter.Create(3, new byte[28])] = new(new Dictionary<GovActionId, VotingProcedure>
                {
                    [GovActionId.Create(new byte[32], 0)] = VotingProcedure.Create(1, null)
                })
            })),
            "proposal procedures" => builder.AddProposalProcedure(ProposalProcedure.Create(0, new RewardAccount((byte[])[0xe0, .. new byte[28]]),
                TreasuryWithdrawalsAction.Create(2, [], null), Anchor.Create("https://example.invalid", new byte[32]))),
            "donation" => builder.SetDonation(1),
            "treasury value" => builder.SetTreasuryValue(5),
            "zero treasury value" => builder.SetTreasuryValue(0),
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
    }

    private static (TransactionBuilder, ResolvedInput[]) InlineMint(int language, string where)
    {
        PostAlonzoTransactionOutput inline = PostAlonzoTransactionOutput.Create(new Address(PayAddress), Funds.Output.Amount(), DatumOptionExtensions.InlineDatumFrom(Datum));
        TransactionBuilder builder = Mint(Probe(language, "red ctx")).AddReferenceInput(Reference.Outref)
            .AddOutput(where is "output" or "all" ? inline : Funds.Output);
        return (builder, [where is "input" or "all" ? new(Funds.Outref, inline) : Funds,
            where is "reference input" or "all" ? new(Reference.Outref, inline) : Reference]);
    }

    private static PlutusDataConstr V3Output(TransactionBuilder builder)
    {
        PlutusDataConstr info = Assert.IsType<PlutusDataConstr>(ScriptContextBuilder.BuildTxInfoV3(builder.BuildBody(), builder.BuildWitnessSet(), [], null));
        return Assert.IsType<PlutusDataConstr>(Assert.Single(Assert.IsType<PlutusDataList>(info.Fields[2]).Values));
    }

    private static ResolvedInput NativeReference(ResolvedInput input, NativeScript script) => new(input.Outref,
        PostAlonzoTransactionOutput.Create(new Address(input.Output.Address()), input.Output.Amount(),
            scriptRef: new CborEncodedValue(CborSerializer.Serialize(MultiSigScript.Create(0, script)))));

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
        TransactionBuilder builder = Mint(a).AddMint(bPolicy, "00", 1, b, bRed)
            .SetRedeemers(RedeemerWire((1, aIndex, swap ? bRed : aRed), (1, bIndex, swap ? aRed : bRed)));
        return (builder, aIndex, bIndex);

        static Script PolicyProbe(int language) => Probe(language, language == 3 ? "ctx" : "red ctx",
            EqualsData(Field(Field("ctx", 0), language == 1 ? 2 : 3), Data(language == 3 ? "I 200000" : AdaFee)),
            EqualsData(Field(Field("ctx", language == 3 ? 2 : 1), 0), language == 3 ? Field("ctx", 1) : "red"),
            $"[ [ (builtin equalsInteger) {Tag(Field("ctx", language == 3 ? 2 : 1))} ] (con integer 0) ]");
    }

    private static void CheckResult(EvaluationResult result, ulong index)
    {
        Assert.Equal((1, index), (result.RedeemerTag, result.Index));
        Assert.True(result.ExUnits.Mem > 0 && result.ExUnits.Steps > 0);
    }

    private static RedeemerList RedeemerWire(params (int Tag, ulong Index, CodecPlutusData Data)[] entries) =>
        RedeemerList.Create([.. entries.Select(entry => RedeemerEntry.Create(entry.Tag, entry.Index, entry.Data, ExUnits.Create(0, 0)))]);

    private static Script Probe(int language, string parameters, params string[] checks)
    {
        string body = "(con unit ())";
        foreach (string check in checks.Reverse())
        {
            body = $"(force [ [ [ (force (builtin ifThenElse)) {check} ] (delay {body}) ] (delay (error)) ])";
        }
        foreach (string parameter in parameters.Split(' ').Reverse())
        {
            body = $"(lam {parameter} {body})";
        }
        byte[] wrapped = TestScripts.Wrap($"(program 1.0.0 {body})");
        return language switch
        {
            1 => PlutusV1Script.Create(1, wrapped),
            2 => PlutusV2Script.Create(2, wrapped),
            _ => PlutusV3Script.Create(3, wrapped)
        };
    }

    private static string Data(string value) => $"(con data ({value}))";
    private static string EqualsData(string left, string right) => $"[ [ (builtin equalsData) {left} ] {right} ]";
    private static string Tag(string data) => $"[ (force (force (builtin fstPair))) [ (builtin unConstrData) {data} ] ]";
    private static string Fields(string data) => $"[ (force (force (builtin sndPair))) [ (builtin unConstrData) {data} ] ]";
    private static string Field(string data, int index) => $"[ (force (builtin headList)) {Drop(Fields(data), index)} ]";
    private static string Drop(string fields, int index) => index == 0 ? fields : $"[ (force (builtin tailList)) {Drop(fields, index - 1)} ]";
    private static string Outref(TransactionInput input) => $"{Hex(input.TransactionId)}#{input.Index}";
    private static string Hex(ReadOnlyMemory<byte> bytes) => Convert.ToHexStringLower(bytes.Span);

    private static string Show(PlutusData data) => data switch
    {
        PlutusDataInteger integer => $"I {integer.Value}",
        PlutusDataByteString bytes => $"B #{Hex(bytes.Value)}",
        PlutusDataConstr constructor => $"Constr {constructor.Tag} [{string.Join(", ", constructor.Fields.Select(Show))}]",
        PlutusDataList list => $"List [{string.Join(", ", list.Values.Select(Show))}]",
        PlutusDataMap map => $"Map [{string.Join(", ", map.Entries.Select(pair => $"({Show(pair.Key)}, {Show(pair.Value)})"))}]",
        _ => throw new ArgumentOutOfRangeException(nameof(data))
    };
}
