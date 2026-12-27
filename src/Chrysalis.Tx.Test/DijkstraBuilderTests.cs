using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Fees;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Providers;
using Chrysalis.Wallet.Models.Keys;
using Xunit;

namespace Chrysalis.Tx.Test;

/// <summary>
/// What the builders write in the Dijkstra era. "LG" is the ledger's golden Dijkstra transaction (cardano-ledger 48bf9494a9, eras/dijkstra/impl/golden/tx.cbor);
/// "DN" is the transfer that a cardano-node 11.2.1 accepted on DijkstraNet at protocol version 12, with the parameters that cardano-cli printed
/// (Chrysalis.IntegrationTests/Golden/Dijkstra); "CDDL" is dijkstra.cddl of cardano-ledger 48bf9494a9.
/// </summary>
public sealed class DijkstraBuilderTests
{
    private static readonly Script V4 = PlutusV4Script.Create(Convert.FromHexString("4701000022220011"));
    private static readonly Script V3 = PlutusV3Script.Create(Convert.FromHexString("4701000022220011"));

    // LG's key 5 holds the entry [0, 0] => [data, [5000, 5000]], here as a map of one.
    private const string LedgerRedeemers = "05A1" + "82000082D87A9F9F01FFA1024132FF82191388191388";

    // The transactions inside GenTx_Conway and GenTx_Dijkstra and the id inside GenTxId_Dijkstra
    // (ouroboros-consensus release-ouroboros-consensus-6.1.0.0, ouroboros-consensus-cardano/golden/cardano/QueryVersion3/CardanoNodeToClientVersion20).
    [Theory]
    [InlineData(Era.Conway, "84A300D901028001800200A0F5F6")]
    [InlineData(Era.Dijkstra, "83A300D901028001800200A0F6")]
    public void AnEmptyTransactionIsTheConsensusGolden(Era era, string expected)
    {
        TransactionBuilder builder = new TransactionBuilder().SetEra(era);
        Transaction transaction = builder.Build();
        Assert.Equal(expected, Convert.ToHexString(transaction.ToCbor()));
        Assert.Equal("3da9a3b38dce0e87ca4a88f3328caac7a970cf9ac40424cde2b675768d11f11b", transaction.Id.ToString());
        Assert.Equal(era, builder.Era);
    }

    // DN at the fee the node took, in the envelope without the flag. Its two outputs hold neither datum nor script, so they are written as the lists the ledger writes
    // (cardano-ledger 95b369053f, Babbage/TxOut.hs:514-519); DN holds them as maps, so the id differs. A draft keeps its own era unless the TxBuilder names one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATransferIsTheAcceptedOneWithItsOutputsAsLists(bool onTheDraft)
    {
        TxBuilder builder = new TxBuilder(await DijkstraNet.Provider()).AddInput(DijkstraNet.Funds).PayLovelace(DijkstraNet.Own, 2_000_000)
            .SetChangeAddress(DijkstraNet.Own).SetMinimumFee(168_493);
        Transaction built = await (onTheDraft ? builder.CompleteAsync(new TransactionBuilder().SetEra(Era.Dijkstra), TestContext.Current.CancellationToken)
            : builder.SetEra(Era.Dijkstra).CompleteAsync(TestContext.Current.CancellationToken));
        DijkstraTransaction transaction = Assert.IsType<DijkstraTransaction>(built.Value);
        string address = "5839" + Convert.ToHexString(DijkstraNet.Funds.Output.Address.Span);
        string accepted = Convert.ToHexString(Transaction.Read(DijkstraNet.Accepted(), Era.Conway).Body.Raw.Span);
        Assert.Equal(accepted.Replace("A200" + address + "01", "82" + address, StringComparison.Ordinal), Convert.ToHexString(transaction.Body.Raw.Span));
        Assert.Equal("711ca768784a7765be30ba2638aebb8459ba41cbc4d8aaab219fcfdebb2a8aac", built.Id.ToString());
        Assert.Equal("A0", Convert.ToHexString(transaction.Witnesses.Raw.Span));
    }

    // LG holds witness key 8 with alwaysSucceeds 3 and, in its key 5 map, the entry [0, 0] => [data, [5000, 5000]] (CDDL:869-896). The ledger's list keeps the last
    // entry of a target (cardano-ledger 48bf9494a9, Alonzo/TxWits.hs:566-569), so a list is written as that map: in the Dijkstra form, and in the Conway form at version 12.
    [Theory]
    [InlineData(Era.Dijkstra, "A2" + LedgerRedeemers + "08D9010281484701000022220011")]
    [InlineData(Era.Conway, "A1" + LedgerRedeemers)]
    public async Task ARedeemerListIsWrittenAsTheLedgersMap(Era era, string expected)
    {
        PlutusData data = CborSerializer.Deserialize<PlutusData>(Convert.FromHexString("D87A9F9F01FFA1024132FF"));
        TransactionBuilder builder = TransactionBuilder.Create(await DijkstraNet.Parameters()).SetEra(era).SetScriptDataHash(new Hash32(new byte[32]))
            .SetRedeemers(RedeemerList.Create([RedeemerEntry.Create(0, 0, PlutusInt.Create(1), ExUnits.Create(1, 1)), RedeemerEntry.Create(0, 0, data, ExUnits.Create(5000, 5000))]));
        if (era is Era.Dijkstra) { _ = builder.AddPlutusScript(V4).AddPlutusScript(V4); }
        Assert.Equal(expected, Convert.ToHexString(builder.Build().Witnesses.Raw.Span));
    }

    // A list in the Dijkstra form is hashed as the map it is written as: the hash of AV4ViewIsHashed, made with coreutils' b2sum -l 256 over that map, the datum and the V4 view.
    [Fact]
    public async Task TheScriptDataHashOfAListIsTheMapsHash()
    {
        CostMdls models = new(null, null, null, CborList.Create<long>([1, 2, 3], isIndefinite: true));
        TransactionBuilder builder = TransactionBuilder.Create(await DijkstraNet.Parameters() with { CostModelsForScriptLanguage = models }).SetEra(Era.Dijkstra)
            .AddPlutusData(PlutusInt.Create(42)).SetRedeemers(RedeemerList.Create([RedeemerEntry.Create(0, 0, PlutusInt.Create(1), ExUnits.Create(100, 8000))]))
            .ComputeAndSetScriptDataHash([V4]);
        Assert.Equal("48acac6ec0a145f9d048bad0dd5d08ca94ae6041e62bfe5b101f1fb36e485871", builder.BuildBody().ScriptDataHash.ToString());
    }

    // CDDL:530: account_registration_deposit_cert = (7, credential, coin), and no certificate 0 or 1 (cardano-ledger 48bf9494a9, Dijkstra/TxCert.hs:241);
    // the deposit is DN's stakeAddressDeposit. TxBuilder refuses certificates 0 and 1 at version 12 in either form, Build() both in the Dijkstra form.
    [Theory]
    [InlineData(Era.Conway)]
    [InlineData(Era.Dijkstra)]
    public async Task AStakeRegistrationStatesItsDeposit(Era era)
    {
        Credential key = Credential.Create(0, new Hash28(new byte[28]));
        Transaction transaction = await (await Register(era)).AddRegisterStake(key, 2_000_000).CompleteAsync(TestContext.Current.CancellationToken);
        Assert.Equal("83078200581C" + new string('0', 56) + "1A001E8480", Convert.ToHexString(Assert.Single(transaction.Body.Certificates!.Value).Raw.Span));
        Assert.Equal(9_998_000_000UL, transaction.Body.Fee + Assert.Single(transaction.Body.Outputs).Amount.Lovelace);
        TransactionRuleException refused = await Assert.ThrowsAsync<TransactionRuleException>(async () => await (await Register(era)).AddRegisterStake(key).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(TransactionRule.CertificateWithoutDeposit, refused.Rule);
        refused = await Assert.ThrowsAsync<TransactionRuleException>(async () => await (await Register(era)).AddDeregisterStake(key).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(TransactionRule.CertificateWithoutDeposit, refused.Rule);
        TransactionBuilder low = new TransactionBuilder().SetEra(era).AddCertificate(StakeDeregistration.Create(key));
        Assert.Equal(era is Era.Dijkstra, Record.Exception(() => low.Build()) is TransactionRuleException { Rule: TransactionRule.CertificateWithoutDeposit });
        low = new TransactionBuilder().SetEra(era).AddCertificate(StakeRegistration.Create(key));
        Assert.Equal(era is Era.Dijkstra, Record.Exception(() => low.Build()) is TransactionRuleException { Rule: TransactionRule.CertificateWithoutDeposit });
    }

    private static async Task<TxBuilder> Register(Era era) =>
        new TxBuilder(await DijkstraNet.Provider()).SetEra(era).AddInput(DijkstraNet.Funds).SetChangeAddress(DijkstraNet.Own);

    // The refusals are the library's own; no outside value stands behind their text.
    [Theory]
    [InlineData(Era.Dijkstra, false, "UseEvaluator")]
    [InlineData(Era.Dijkstra, true, "UseEvaluator")]
    [InlineData(Era.Conway, false, "SetEra(Era.Dijkstra)")]
    public async Task AV4ScriptNeedsTheEraAndGivenUnits(Era era, bool referenced, string wayOut)
    {
        NotSupportedException error = await Assert.ThrowsAsync<NotSupportedException>(async () => await (await SpendV4(era, referenced)).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Contains(wayOut, error.Message, StringComparison.Ordinal);
    }

    // The ledger's rule by hand (cardano-ledger 48bf9494a9, Conway/Tx.hs:110-152, at DN's parameters): 155,381, 44 a signed byte, 1,000 x 0.0577 + 200,000 x 0.0000721
    // = 72.12 rounded up to 73, and 15 for each of the reference script's 8 bytes.
    [Theory]
    [InlineData(false, 73UL)]
    [InlineData(true, 73UL + 120)]
    public async Task AV4SpendWithGivenUnitsIsPricedByTheLedgersRule(bool referenced, ulong scripts)
    {
        TxBuilder builder = (await SpendV4(Era.Dijkstra, referenced)).UseEvaluator((_, _, _) => Task.FromResult<IReadOnlyList<EvaluationResult>>([new(0, 0, new(1_000, 200_000))]));
        Transaction signed = (await builder.CompleteAsync(TestContext.Current.CancellationToken)).Sign(new PrivateKey(new byte[32], new byte[32]));
        Assert.Equal(155_381 + (44 * (ulong)signed.Size) + scripts, signed.Body.Fee);
        Assert.Equal(referenced, signed.Witnesses.PlutusV4Scripts is null);
    }

    private static async Task<TxBuilder> SpendV4(Era era, bool referenced)
    {
        ResolvedInput locked = new(TransactionInput.Create(new TxId(new byte[32]), 0), PostAlonzoTransactionOutput.Create(new AddressBytes((byte[])[0x70, .. V4.Hash().AsSpan()]),
            Lovelace.Create(5_000_000), InlineDatumOption.From(PlutusInt.Create(42)), referenced ? new CborEncodedValue(CborSerializer.Serialize(V4)) : null));
        return new TxBuilder(new CliSnapshotProvider(await DijkstraNet.Parameters(), [DijkstraNet.Funds, locked])).SetEra(era).AddInput(locked, PlutusInt.Create(0))
            .ProvideScript(V4).ProvideCollateral([DijkstraNet.Funds]).SetChangeAddress(DijkstraNet.Own);
    }

    // From protocol version 12 the reference scripts of the transaction's own outputs, the collateral return included, count as provided (cardano-ledger 48bf9494a9,
    // Dijkstra/Rules/Utxow.hs:285-289, Dijkstra/UTxO.hs:227-236), and a witness script that one of them holds too is extraneous (Babbage/Rules/Utxow.hs:213-221).
    [Theory]
    [InlineData(Era.Conway)]
    [InlineData(Era.Dijkstra)]
    public async Task AScriptThatAnOutputAlsoHoldsIsRefusedFromVersion12(Era era)
    {
        TransactionRuleException refused = await Assert.ThrowsAsync<TransactionRuleException>(async () => await (await MintAndDeploy(12, era)).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(TransactionRule.ScriptAlsoInOutput, refused.Rule);
        Assert.StartsWith("Output 0 holds script ", refused.Message, StringComparison.Ordinal);
    }

    // At version 11 only the inputs' reference scripts count as provided (cardano-ledger 48bf9494a9, Babbage/Rules/Utxow.hs:362-365,
    // run by Conway/Rules/Utxow.hs:209): the script is in the witness set and in the output.
    [Fact]
    public async Task AScriptThatAnOutputAlsoHoldsIsBuiltAtVersion11()
    {
        Transaction built = await (await MintAndDeploy(11, Era.Conway)).CompleteAsync(TestContext.Current.CancellationToken);
        Assert.Single(built.Witnesses.PlutusV3Scripts!.Value);
        Assert.Contains(built.Body.Outputs, output => output is PostAlonzoTransactionOutput { ScriptRef: { } });
    }

    private static async Task<TxBuilder> MintAndDeploy(ulong major, Era era)
    {
        ProtocolParams pp = await DijkstraNet.Parameters() with { ProtocolVersion = ProtocolVersion.Create(major, 0) };
        return new TxBuilder(new CliSnapshotProvider(pp, [DijkstraNet.Funds])).SetEra(era).AddInput(DijkstraNet.Funds)
            .AddMint(PolicyId.Parse(V3.HashHex()), new() { ["00"] = 1 }, V3, PlutusInt.Create(0)).DeployScript(V3, DijkstraNet.Own).SetChangeAddress(DijkstraNet.Own)
            .UseEvaluator((_, _, _) => Task.FromResult<IReadOnlyList<EvaluationResult>>([new(1, 0, new(1_000, 200_000))]));
    }

    // The collateral return is an own output too (Dijkstra/UTxO.hs:227-236): Build() refuses the script there in the Dijkstra form, and the checks before balancing at version 12 in either.
    [Fact]
    public async Task AScriptThatTheCollateralReturnHoldsIsRefused()
    {
        ProtocolParams pp = await DijkstraNet.Parameters();
        TransactionBuilder Low(Era era) => TransactionBuilder.Create(pp).SetEra(era).AddInput(DijkstraNet.Funds.Outref).AddMint(PolicyId.Parse(V3.HashHex()), "00", 1, V3, PlutusInt.Create(0))
            .SetCollateralReturn(new OutputBuilder(DijkstraNet.Own, Lovelace.Create(5_000_000)).WithScriptRef(V3).Build());
        TransactionRuleException built = Assert.Throws<TransactionRuleException>(() => Low(Era.Dijkstra).Build());
        TransactionRuleException finalized = await Assert.ThrowsAsync<TransactionRuleException>(() => new TxBuilder(new CliSnapshotProvider(pp, [DijkstraNet.Funds]))
            .Finalize(Low(Era.Conway), DijkstraNet.Own, [DijkstraNet.Funds], [DijkstraNet.Funds], [DijkstraNet.Funds], [], cancellationToken: TestContext.Current.CancellationToken));
        Assert.StartsWith("The collateral return holds script ", built.Message, StringComparison.Ordinal);
        Assert.StartsWith("The collateral return holds script ", finalized.Message, StringComparison.Ordinal);
    }

    // The rule counts every script of the witness set, native ones too (cardano-ledger 48bf9494a9, Dijkstra/Rules/Utxow.hs:273-275).
    [Fact]
    public void ANativeScriptThatAnOutputAlsoHoldsIsRefused()
    {
        NativeScript native = ScriptAll.Create(CborList.Create<NativeScript>([]));
        TransactionBuilder low = new TransactionBuilder().SetEra(Era.Dijkstra).AddMint(PolicyId.Parse(native.HashHex()), "00", 1).AddNativeScript(native)
            .AddOutput(new OutputBuilder(DijkstraNet.Own, Lovelace.Create(5_000_000)).WithScriptRef(MultiSigScript.Create(native)));
        TransactionRuleException refused = Assert.Throws<TransactionRuleException>(() => low.Build());
        Assert.Equal(TransactionRule.ScriptAlsoInOutput, refused.Rule);
        Assert.StartsWith($"Output 0 holds script {native.HashHex()} ", refused.Message, StringComparison.Ordinal);
    }

    // The policy's native script [0, key hash] stands on an output of the transaction and nowhere else, where the Dijkstra form counts it as provided (cardano-ledger 48bf9494a9, Dijkstra/UTxO.hs:227-236):
    // its key signs beside the input's, and the fee pays for both signatures.
    [Fact]
    public async Task TheKeyOfANativeScriptThatOnlyAnOutputHoldsIsPriced()
    {
        ProtocolParams pp = await DijkstraNet.Parameters();
        NativeScript native = ScriptPubKey.Create(new KeyHash(new byte[28]));
        Transaction built = TransactionBuilder.Create(pp).SetEra(Era.Dijkstra).AddInput(DijkstraNet.Funds.Outref).AddMint(PolicyId.Parse(native.HashHex()), "00", 1)
            .AddOutput(new OutputBuilder(DijkstraNet.Own, Lovelace.Create(5_000_000)).WithScriptRef(MultiSigScript.Create(native)))
            .CalculateFee([], changeAddress: DijkstraNet.Own, resolvedInputs: [DijkstraNet.Funds]).Build();
        Assert.Equal(2, built.MissingSigners([DijkstraNet.Funds]).Count);
        Assert.Equal(FeeEngine.MinFee(built, pp, extraVKeyWitnesses: 2), built.Body.Fee);
    }

    [Fact]
    public async Task AnEraTheBuildersDoNotWriteIsRefused()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => new TransactionBuilder().SetEra(Era.Babbage));
        CliSnapshotProvider provider = await DijkstraNet.Provider();
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => new TxBuilder(provider).SetEra(Era.Babbage));
    }
}

/// <summary>The DijkstraNet capture "DN": the network's parameters, the UTxO spent and the transaction the node accepted.</summary>
internal static class DijkstraNet
{
    internal const string Own = "addr_test1qzlzf3r9e3hc2drlgtywenw9d96wncr8f4vpscrwta3yss2c4m8t75al4ghp6fwk660u7he20tcy0nfz7swcfcwfs0fsfhnhgn";

    internal static ResolvedInput Funds => new(TransactionInput.Create(TxId.Parse("d5d2a7c1a2d7e08415e381ae91b2a50a63ea2135611e8890d195a9e40d5f7175"), 0),
        new OutputBuilder(Own, Lovelace.Create(10_000_000_000)).Build());

    internal static byte[] Accepted() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "dijkstra", "conway.transaction.cbor"));

    // cardano-cli's JSON, read by the Koios provider, whose endpoint serves it as it is.
    internal static Task<ProtocolParams> Parameters() =>
        DijkstraProviderTests.Read("koios", DijkstraProviderTests.Parameters().ToJsonString(), source => source.GetParametersAsync(TestContext.Current.CancellationToken));

    internal static async Task<CliSnapshotProvider> Provider() => new(await Parameters(), [Funds]);
}
