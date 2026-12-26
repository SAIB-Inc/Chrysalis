using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Wallet.Utils;
using Xunit;

namespace Chrysalis.Tx.Test;

public class TransactionBuilderTests
{
    private static readonly byte[] FakeAddress = new byte[57];

    private static TransactionInput MakeInput(byte hashByte, ulong index)
    {
        byte[] hash = new byte[32];
        hash[0] = hashByte;
        return TransactionInput.Create(new TxId(hash), index);
    }

    private static AlonzoTransactionOutput MakeOutput(ulong lovelace) =>
        AlonzoTransactionOutput.Create(
            AddressBytes.Create(FakeAddress),
            Lovelace.Create(lovelace),
            null);

    private static PlutusV3Script MakeScript()
    {
        byte[] bytes = new byte[32];
        bytes[0] = 0xAA;
        return PlutusV3Script.Create(bytes);
    }

    private static StakeRegistration MakeCertificate() =>
        StakeRegistration.Create(Credential.Create(0, new Hash28(new byte[28])));

    // ── Auto-integrate RedeemerSet ──

    [Fact]
    public void BuildAutoIntegratesRedeemerSet()
    {
        TransactionBuilder builder = new();

        InputBuilderResult input = new InputBuilder(MakeInput(1, 0), MakeOutput(10_000_000))
            .PlutusScript(MakeScript(), PlutusInt.Create(0), PlutusInt.Create(1));

        builder
            .AddInput(input)
            .AddOutput(MakeOutput(5_000_000))
            .SetFee(200_000);

        // RedeemerSet has redeemers, Redeemers is null
        Assert.True(builder.RedeemerSet.HasRedeemers);
        Assert.Null(builder.Redeemers);

        // Build() integrates them, and refuses their 0 units
        _ = Assert.Throws<InvalidOperationException>(() => builder.Build());
        Assert.NotNull(builder.Redeemers);
    }

    [Fact]
    public void BuildDoesNotOverrideManualRedeemers()
    {
        TransactionBuilder builder = new();
        Assert.False(builder.Redeemers.HasValue);
        Redeemers manualRedeemers = RedeemerList.Create([
            RedeemerEntry.Create(0, 0, PlutusInt.Create(42), ExUnits.Create(100, 200))
        ]);

        builder.SetRedeemers(manualRedeemers);

        // Add an input with redeemer to RedeemerSet
        InputBuilderResult input = new InputBuilder(MakeInput(1, 0), MakeOutput(10_000_000))
            .PlutusScript(MakeScript(), PlutusInt.Create(0), PlutusInt.Create(1));
        builder.AddInput(input);

        builder
            .AddOutput(MakeOutput(5_000_000))
            .SetFee(200_000);

        Assert.Null(builder.BuildBody().NetworkId);
        _ = builder.SetNetworkId(0);
        Assert.Equal(0, builder.BuildBody().NetworkId);

        // Manual redeemers should take precedence
        Assert.NotNull(builder.BuildWitnessSet().Redeemers);
        Assert.Same(manualRedeemers.Value, builder.Redeemers?.Value);

        _ = builder.SetRedeemers(default);
        Assert.True(builder.Redeemers.HasValue);
        Assert.Null(builder.BuildWitnessSet().Redeemers);
        Assert.True(builder.Redeemers.HasValue);
        Assert.Equal(0, builder.BuildBody().NetworkId);
    }

    // ── RedeemerSet pointers count every input, policy, reward account and certificate of the body ──

    [Theory]
    [InlineData((byte)0, 1UL)] // the key input 00… sorts before the script input 01…
    [InlineData((byte)2, 0UL)] // the key input 02… sorts after it
    public void SpendRedeemerPointsAtItsInputsPlaceAmongAllInputs(byte keyInput, ulong index)
    {
        TransactionBuilder builder = new TransactionBuilder()
            .AddInput(MakeInput(keyInput, 0))
            .AddInput(new InputBuilder(MakeInput(1, 0), MakeOutput(10_000_000)).PlutusScriptInlineDatum(MakeScript(), PlutusInt.Create(42)))
            .AddOutput(MakeOutput(5_000_000))
            .SetFee(200_000);

        RedeemerKey key = OnlyRedeemer(builder).Key;
        Assert.Equal((0, index), (key.Tag, key.Index));
    }

    [Theory]
    [InlineData('1', 1UL)] // the policy 11… without a redeemer sorts before BB…
    [InlineData('C', 0UL)] // the policy CC… sorts after BB…
    public void MintRedeemerPointsAtItsPolicysPlaceAmongAllPolicies(char other, ulong index)
    {
        TransactionBuilder builder = SimpleBuilder()
            .AddMint(PolicyId.Parse(new string(other, 56)), "00", 1)
            .AddMint(PolicyId.Parse(new string('B', 56)), "00", 1, MakeScript(), PlutusInt.Create(7));

        RedeemerKey key = OnlyRedeemer(builder).Key;
        Assert.Equal((1, index), (key.Tag, key.Index));
    }

    [Theory]
    [InlineData("F0", '1', 1UL)] // the script account F0 11… without a redeemer sorts before F0 BB…
    [InlineData("E0", '0', 0UL)] // a key account sorts after the script accounts, though E0 is below F0 bytewise
    public void RewardRedeemerPointsAtItsAccountsPlaceInLedgerOrder(string header, char other, ulong index)
    {
        TransactionBuilder builder = SimpleBuilder()
            .AddWithdrawal(header + new string(other, 56), 0)
            .AddWithdrawal("F0" + new string('B', 56), 0, MakeScript(), PlutusInt.Create(9));

        RedeemerKey key = OnlyRedeemer(builder).Key;
        Assert.Equal((3, index), (key.Tag, key.Index));
    }

    [Fact]
    public void RedeemerOfAnInputNoLongerInTheBodyIsDropped()
    {
        TransactionBuilder builder = SimpleBuilder()
            .AddInput(new InputBuilder(MakeInput(1, 0), MakeOutput(10_000_000)).PlutusScriptRef(((Script)MakeScript()).Hash(), PlutusInt.Create(42)))
            .SetInputs([MakeInput(0, 0)]);

        Assert.Null(builder.Build().Witnesses.Redeemers);
    }

    [Fact]
    public void CertificateRedeemerAtOrPastTheBodysCertificateCountIsDropped()
    {
        TransactionBuilder builder = SimpleBuilder().AddCertificate(MakeCertificate(), MakeScript(), PlutusInt.Create(3));
        _ = builder.RedeemerSet.AddCert(1, PlutusInt.Create(4));

        RedeemerKey key = OnlyRedeemer(builder).Key;
        Assert.Equal((2, 0UL), (key.Tag, key.Index));
    }

    // ── Redeemers built again from what the builder holds ──

    // After a first build, and units measured for it, each change reaches the next build: a redeemer replaced, or an input, a mint, a withdrawal or a certificate added.
    // The units stay with a redeemer whose purpose and data did not change, even where its place moved; a new or a replaced redeemer has none.
    [Theory]
    [InlineData("redeemer", "0:0:01:7 1:0:03:0")]
    [InlineData("input", "0:1:01:7 1:0:02:7")]
    [InlineData("mint", "0:0:01:7 1:0:03:0 1:1:02:7")]
    [InlineData("withdrawal", "0:0:01:7 1:0:02:7 3:0:03:0")]
    [InlineData("certificate", "0:0:01:7 1:0:02:7 2:0:03:0")]
    public void EachChangeAfterAFirstBuildReachesTheNextBuild(string change, string expected)
    {
        PlutusV3Script script = MakeScript();
        PolicyId policy = PolicyId.Parse(((Script)script).HashHex());
        TransactionBuilder builder = new TransactionBuilder()
            .AddInput(new InputBuilder(MakeInput(2, 0), MakeOutput(10_000_000)).PlutusScriptInlineDatum(script, PlutusInt.Create(1)))
            .AddOutput(MakeOutput(5_000_000))
            .SetFee(200_000)
            .AddMint(policy, "aa", 1, script, PlutusInt.Create(2));
        _ = builder.BuildInEra();
        Assert.True(TransactionBuilderExtensions.UpdateRedeemersWithEvalResults(builder, [new EvaluationResult(0, 0, new(7, 8)), new EvaluationResult(1, 0, new(7, 8))]));

        _ = change switch
        {
            "redeemer" => builder.AddMint(policy, "bb", 1, script, PlutusInt.Create(3)),
            "input" => builder.AddInput(MakeInput(1, 0)),
            "mint" => builder.AddMint(PolicyId.Parse(new string('0', 56)), "00", 1, script, PlutusInt.Create(3)),
            "withdrawal" => builder.AddWithdrawal("F0" + new string('B', 56), 0, script, PlutusInt.Create(3)),
            _ => builder.AddCertificate(MakeCertificate(), script, PlutusInt.Create(3))
        };

        RedeemerMap redeemers = Assert.IsType<RedeemerMap>(builder.BuildInEra().Witnesses.Redeemers?.Value);
        Assert.Equal(expected, string.Join(' ', redeemers.Value.OrderBy(entry => entry.Key.Tag).ThenBy(entry => entry.Key.Index)
            .Select(entry => $"{entry.Key.Tag}:{entry.Key.Index}:{Convert.ToHexString(CborSerializer.Serialize(entry.Value.Data))}:{entry.Value.ExUnits.Mem}")));
    }

    // ── AddMint with script ──

    [Fact]
    public void AddMintWithScriptAutoTracksRedeemerAndScript()
    {
        TransactionBuilder builder = new();
        PlutusV3Script script = MakeScript();
        string policyHex = "AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD";

        builder.AddMint(PolicyId.Parse(policyHex), "00", 1, script, PlutusInt.Create(0));

        Assert.NotNull(builder.Mint);
        Assert.True(builder.RedeemerSet.HasRedeemers);
    }

    [Fact]
    public void AddMintMultiAssetWithScriptAutoTracks()
    {
        TransactionBuilder builder = new();
        PlutusV3Script script = MakeScript();
        MultiAssetMint mint = MintBuilder.Create()
            .AddToken(PolicyId.Parse("AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD"), "00", 1)
            .AddToken(PolicyId.Parse("AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD"), "01", 5)
            .Build();

        builder.AddMint(mint, script, PlutusInt.Create(0));

        Assert.NotNull(builder.Mint);
        Assert.True(builder.RedeemerSet.HasRedeemers);
    }

    [Fact]
    public void AddMintTwiceUnderOnePolicySumsTheSharedAssetAndKeepsTheOthers()
    {
        string policyHex = new('A', 56);
        PolicyId policy = PolicyId.Parse(policyHex);
        TransactionBuilder builder = new();

        _ = builder.AddMint(MintBuilder.Create().AddToken(policy, "0A", 3).AddToken(policy, "0B", 4).Build())
            .AddMint(MintBuilder.Create().AddToken(policy, "0B", 2).AddToken(policy, "0C", 5).Build());

        Dictionary<string, long> assets = builder.Mint!.Value.SignedTokenBundleByPolicyId(policyHex)!;
        Assert.Equal(3, assets.Count);
        Assert.Equal(3L, assets["0A"]);
        Assert.Equal(6L, assets["0B"]);
        Assert.Equal(5L, assets["0C"]);
    }

    [Fact]
    public void MintBuilderLeavesOutAnAssetThatAddsUpToZeroAndAPolicyLeftWithNone()
    {
        string keptHex = new('A', 56);
        PolicyId kept = PolicyId.Parse(keptHex);
        PolicyId emptied = PolicyId.Parse(new string('B', 56));

        MultiAssetMint mint = MintBuilder.Create().AddToken(kept, "0A", 3).AddToken(kept, "0B", 4).AddToken(kept, "0A", -3)
            .AddToken(emptied, "0C", 5).AddToken(emptied, "0C", -5).Build();

        _ = Assert.Single(mint.Value);
        Assert.Equal(new KeyValuePair<string, long>("0B", 4), Assert.Single(mint.SignedTokenBundleByPolicyId(keptHex)!));
        Assert.Empty(MintBuilder.Create().AddToken(kept, "0A", 2).AddToken(kept, "0A", -2).AddToken(emptied, "0C", 0).Build().Value);
    }

    // A bundle's asset names are upper-case hex keys, found in either case.
    [Fact]
    public void ABundleByPolicyIdFindsAnAssetNameInEitherCase()
    {
        PolicyId policy = PolicyId.Parse(new string('A', 56));
        MultiAssetMint mint = MintBuilder.Create().AddToken(policy, "AB", 3).Build();
        Assert.Equal(3UL, MultiAssetExtensions.TokenBundleByPolicyId(mint, policy.ToString())!["ab"]);
        Assert.Equal(3L, mint.SignedTokenBundleByPolicyId(policy.ToString())!["ab"]);
    }

    [Fact]
    public void AddMintThenABurnOfTheSameAssetLeavesItOut()
    {
        string policyHex = new('A', 56);
        PolicyId policy = PolicyId.Parse(policyHex);

        TransactionBuilder builder = new TransactionBuilder().AddMint(policy, "0A", 3).AddMint(policy, "0B", 1).AddMint(policy, "0A", -3);

        Assert.Equal(new KeyValuePair<string, long>("0B", 1), Assert.Single(builder.Mint!.Value.SignedTokenBundleByPolicyId(policyHex)!));
    }

    [Theory]
    [InlineData(long.MaxValue, 1L)]
    [InlineData(long.MinValue, -1L)]
    public void MintBuilderRefusesQuantitiesThatAddUpPastALong(long first, long second)
    {
        PolicyId policy = PolicyId.Parse(new string('A', 56));
        MintBuilder builder = MintBuilder.Create().AddToken(policy, "0A", first);

        _ = Assert.Throws<OverflowException>(() => builder.AddToken(policy, "0A", second));
    }

    // What is empty is absent: each setter that clears a field leaves it out of the body or the witness set, where the ledger cannot decode an empty set,
    // list or map, or a donation of 0. The builder still holds what was set.
    [Fact]
    public void SettersThatClearAFieldLeaveItOutOfTheBody()
    {
        TransactionBuilder builder = new TransactionBuilder().AddInput(MakeInput(1, 0)).AddReferenceInput(MakeInput(2, 0)).SetReferenceInputs([])
            .SetWithdrawals(Withdrawals.Create([])).SetMint(MintBuilder.Create().Build()).SetVotingProcedures(new VotingProcedures([])).SetDonation(0);

        ConwayTransactionBody body = builder.BuildBody();

        Assert.Null(body.ReferenceInputs);
        Assert.Null(body.Withdrawals);
        Assert.Null(body.Mint);
        Assert.Null(body.VotingProcedures);
        Assert.Null(body.Donation);
        Assert.NotNull(builder.Mint);
    }

    [Fact]
    public void AMintThatCancelsWholeIsLeftOutOfTheBody()
    {
        PolicyId policy = PolicyId.Parse(new string('A', 56));

        TransactionBuilder builder = new TransactionBuilder().AddInput(MakeInput(1, 0)).AddMint(policy, "0A", 3).AddMint(policy, "0A", -3);

        Assert.Null(builder.BuildBody().Mint);
    }

    // A 0 in a mint given whole, to the first AddMint or to SetMint, adds nothing, as through MintBuilder: the asset is left out, a policy
    // left with none goes, and a mint that comes to nothing is left out of the body. The ledger refuses a 0 in the mint.
    [Theory]
    [InlineData(false)] // the first AddMint
    [InlineData(true)] // SetMint
    public void AZeroInAMintGivenWholeAddsNothing(bool set)
    {
        string keptHex = new('A', 56);
        PolicyId kept = PolicyId.Parse(keptHex), emptied = PolicyId.Parse(new string('B', 56));
        TokenBundleMint zero = TokenBundleMint.Create(CborMap<ReadOnlyMemory<byte>, long>.Create([new(Convert.FromHexString("0C"), 0)]));
        MultiAssetMint mint = MultiAssetMint.Create(CborMap<PolicyId, TokenBundleMint>.Create([
            new(kept, TokenBundleMint.Create(CborMap<ReadOnlyMemory<byte>, long>.Create([new(Convert.FromHexString("0A"), 0), new(Convert.FromHexString("0B"), 4)]))),
            new(emptied, zero)]));
        MultiAssetMint nothing = MultiAssetMint.Create(CborMap<PolicyId, TokenBundleMint>.Create([new(emptied, zero)]));
        TransactionBuilder builder = new TransactionBuilder().AddInput(MakeInput(1, 0));
        TransactionBuilder empty = new TransactionBuilder().AddInput(MakeInput(1, 0));

        _ = set ? builder.SetMint(mint) : builder.AddMint(mint);
        _ = set ? empty.SetMint(nothing) : empty.AddMint(nothing);

        _ = Assert.Single(builder.Mint!.Value.Value);
        Assert.Equal(new KeyValuePair<string, long>("0B", 4), Assert.Single(builder.Mint!.Value.SignedTokenBundleByPolicyId(keptHex)!));
        Assert.Null(empty.BuildBody().Mint);
    }

    [Fact]
    public void SetRedeemersWithAnEmptyMapLeavesThemOutOfTheWitnessSet()
    {
        TransactionBuilder builder = new TransactionBuilder().AddInput(MakeInput(1, 0)).SetRedeemers(RedeemerMap.Create([]));

        Assert.Null(builder.BuildWitnessSet().Redeemers);
    }

    // ── AddCertificate with script ──

    [Fact]
    public void AddCertificateWithScriptAutoTracksRedeemer()
    {
        TransactionBuilder builder = new();
        PlutusV3Script script = MakeScript();

        builder.AddCertificate(MakeCertificate(), script, PlutusInt.Create(0));

        Assert.True(builder.RedeemerSet.HasRedeemers);
        Assert.NotNull(builder.CertificatesList);
    }

    [Fact]
    public void AddCertificateWithScriptAndSignersTracksSigners()
    {
        TransactionBuilder builder = new();
        PlutusV3Script script = MakeScript();
        string signerHex = "AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD";

        builder.AddCertificate(MakeCertificate(), script, PlutusInt.Create(0), KeyHash.Parse(signerHex));

        Assert.NotNull(builder.RequiredSigners);
        Assert.Single(builder.RequiredSigners);
    }

    // ── AddWithdrawal ──

    [Fact]
    public void AddWithdrawalSimpleBuildsSuccessfully()
    {
        TransactionBuilder builder = new();
        string rewardAddr = "E0AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD";

        builder
            .AddWithdrawal(rewardAddr, 5_000_000)
            .AddInput(MakeInput(0, 0))
            .AddOutput(MakeOutput(4_000_000))
            .SetFee(200_000);

        // Should not throw — withdrawal integrated at build time
        _ = builder.Build();
    }

    [Fact]
    public void AddWithdrawalWithScriptAutoTracksRedeemer()
    {
        TransactionBuilder builder = new();
        PlutusV3Script script = MakeScript();
        string rewardAddr = "E0AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD";

        builder.AddWithdrawal(rewardAddr, 5_000_000, script, PlutusInt.Create(0));

        Assert.True(builder.RedeemerSet.HasRedeemers);
    }

    [Theory]
    [InlineData(28)]
    [InlineData(30)]
    public void AddWithdrawalRefusesAnAccountThatIsNot29Bytes(int length)
    {
        TransactionBuilder builder = new();

        _ = Assert.Throws<ArgumentException>(() => builder.AddWithdrawal(new string('E', length * 2), 5_000_000));
    }

    [Theory]
    [InlineData(28)]
    [InlineData(30)]
    public void AddWithdrawalWithScriptRefusesAnAccountThatIsNot29Bytes(int length)
    {
        TransactionBuilder builder = new();
        PlutusV3Script script = MakeScript();

        _ = Assert.Throws<ArgumentException>(() => builder.AddWithdrawal(new string('E', length * 2), 5_000_000, script, PlutusInt.Create(0)));
    }

    [Theory]
    [InlineData("stake1uyehkck0lajq8gr28t9uxnuvgcqrc6070x3k9r8048z8y5gh6ffgw", typeof(FormatException))] // a bech32 address is not hex
    [InlineData("E0AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCC", typeof(ArgumentException))] // 28 bytes
    public void AddRewardRefusesTextThatIsNotARewardAccountAsAddWithdrawalDoes(string text, Type refusal)
    {
        _ = Assert.Throws(refusal, () => new TransactionBuilder().AddWithdrawal(text, 1));
        _ = Assert.Throws(refusal, () => new RedeemerBuilder().AddReward(text, PlutusInt.Create(0)));
    }

    [Fact]
    public void SetWithdrawalsRefusesAnAccountThatIsNot29Bytes()
    {
        TransactionBuilder builder = new();
        Withdrawals withdrawals = Withdrawals.Create(CborMap<RewardAccount, ulong>.Create([new(new RewardAccount(new byte[28]), 5_000_000)]));

        _ = Assert.Throws<ArgumentException>(() => builder.SetWithdrawals(withdrawals));
    }

    [Fact]
    public void SetWithdrawalsReplacesTheWithdrawalsAddedBeforeIt()
    {
        RewardAccount account = new(Convert.FromHexString("E0" + new string('B', 56)));
        TransactionBuilder builder = SimpleBuilder()
            .AddWithdrawal("E0" + new string('A', 56), 1_000_000)
            .AddWithdrawal("E0" + new string('B', 56), 2_000_000)
            .SetWithdrawals(Withdrawals.Create(CborMap<RewardAccount, ulong>.Create([new(account, 5_000_000)])));

        Assert.Equal(KeyValuePair.Create(account, 5_000_000UL), Assert.Single(Assert.NotNull(builder.BuildBody().Withdrawals).Value));
    }

    // ── AddMetadata ──

    [Fact]
    public void AddMetadataIntegratesIntoAuxiliaryData()
    {
        TransactionBuilder builder = new();

        builder
            .AddInput(MakeInput(0, 0))
            .AddOutput(MakeOutput(4_000_000))
            .SetFee(200_000)
            .AddMetadata(674, MetadatumText.Create("test message"));

        Transaction tx = builder.ComputeAndSetAuxDataHash().Build();
        Assert.NotNull(tx.AuxiliaryData);
    }

    [Fact]
    public void AddMultipleMetadataLabels()
    {
        TransactionBuilder builder = new();

        builder
            .AddInput(MakeInput(0, 0))
            .AddOutput(MakeOutput(4_000_000))
            .SetFee(200_000)
            .AddMetadata(674, MetadatumText.Create("msg"))
            .AddMetadata(721, MetadatumText.Create("nft"));

        Transaction tx = builder.ComputeAndSetAuxDataHash().Build();
        Assert.NotNull(tx.AuxiliaryData);
    }

    [Theory]
    [InlineData(false, false, new[] { 674UL, 721UL })] // SetMetadata, then AddMetadata
    [InlineData(true, false, new[] { 721UL })] // AddMetadata, then SetMetadata, which replaces it
    [InlineData(false, true, new[] { 674UL, 721UL })] // SetAuxiliaryData with a native script, then AddMetadata: the script stays
    public void SetAndAddMetadataFollowTheirDocumentedContracts(bool addFirst, bool auxiliaryData, ulong[] labels)
    {
        TransactionMetadatum message = MetadatumText.Create("msg");
        Metadata nft = Metadata.Create(new Dictionary<ulong, TransactionMetadatum> { [721] = MetadatumText.Create("nft") });
        TransactionBuilder builder = addFirst ? SimpleBuilder().AddMetadata(674, message) : SimpleBuilder();
        builder = auxiliaryData
            ? builder.SetAuxiliaryData(PostAlonzoAuxiliaryDataMap.Create(
                transactionMetadata: nft, nativeScripts: CborList.Create<NativeScript>([ScriptPubKey.Create(new KeyHash(new byte[28]))])))
            : builder.SetMetadata(nft);

        Transaction tx = (addFirst ? builder : builder.AddMetadata(674, message)).ComputeAndSetAuxDataHash().Build();
        AuxiliaryData aux = Assert.NotNull(tx.AuxiliaryData);
        Assert.Equal(labels, aux.Metadata?.Value.Keys.Order());
        Assert.Equal(auxiliaryData, aux.NativeScripts is not null);
        Assert.Equal(new Hash32(HashUtil.Blake2b256(CborSerializer.Serialize(aux))), tx.Body.AuxiliaryDataHash);
    }

    // ── Plutus script versions ──

    [Fact]
    public void PlutusV4ScriptIsRefusedNotFiledAsV3()
    {
        TransactionBuilder builder = new TransactionBuilder().AddPlutusScript(PlutusV4Script.Create(new byte[32]));
        Assert.StartsWith("The Conway witness set and the built-in evaluator take Plutus V1 to V3 scripts only:", Assert.Throws<NotSupportedException>(() => builder.BuildWitnessSet()).Message, StringComparison.Ordinal);
    }

    // ── Certificate Deposit/Refund ──

    private static readonly byte[] FakeCredentialHash = new byte[28];

    [Fact]
    public void GetDeposit_RegCert_ReturnsCoinValue()
    {
        // Conway RegCert (tag 7) carries deposit in the certificate itself
        Certificate cert = RegCert.Create(Credential.Create(0, new Hash28(FakeCredentialHash)), 2_000_000);
        Assert.Equal(2_000_000UL, cert.GetDeposit(2_000_000, 500_000_000));
    }

    [Fact]
    public void GetDeposit_StakeRegistration_ReturnsKeyDeposit()
    {
        // Legacy StakeRegistration uses protocol parameter keyDeposit
        Certificate cert = StakeRegistration.Create(Credential.Create(0, new Hash28(FakeCredentialHash)));
        Assert.Equal(2_000_000UL, cert.GetDeposit(2_000_000, 500_000_000));
    }

    [Fact]
    public void GetDeposit_StakeDelegation_ReturnsZero()
    {
        // Non-registration certs return 0 deposit
        Certificate cert = StakeDelegation.Create(Credential.Create(0, new Hash28(FakeCredentialHash)), new PoolId(new byte[28]));
        Assert.Equal(0UL, cert.GetDeposit(2_000_000, 500_000_000));
    }

    [Fact]
    public void GetRefund_UnRegCert_ReturnsCoinValue()
    {
        // Conway UnRegCert (tag 8) carries refund in the certificate
        Certificate cert = UnRegCert.Create(Credential.Create(0, new Hash28(FakeCredentialHash)), 2_000_000);
        Assert.Equal(2_000_000UL, cert.GetRefund(2_000_000));
    }

    [Fact]
    public void GetRefund_StakeDeregistration_ReturnsKeyDeposit()
    {
        // Legacy StakeDeregistration refunds keyDeposit from protocol params
        Certificate cert = StakeDeregistration.Create(Credential.Create(0, new Hash28(FakeCredentialHash)));
        Assert.Equal(2_000_000UL, cert.GetRefund(2_000_000));
    }

    [Fact]
    public void GetRefund_PoolRetirement_ReturnsZero()
    {
        // The pool deposit is returned at the retirement epoch, not in the transaction.
        Certificate cert = PoolRetirement.Create(new PoolId(FakeCredentialHash), 10);
        Assert.Equal(0UL, cert.GetRefund(2_000_000));
    }

    [Fact]
    public void GetRefund_RegCert_ReturnsZero()
    {
        // Registration certs do not produce refunds
        Certificate cert = RegCert.Create(Credential.Create(0, new Hash28(FakeCredentialHash)), 2_000_000);
        Assert.Equal(0UL, cert.GetRefund(2_000_000));
    }

    [Fact]
    public void GetDeposit_UnRegCert_ReturnsZero()
    {
        // Deregistration certs do not require deposits
        Certificate cert = UnRegCert.Create(Credential.Create(0, new Hash28(FakeCredentialHash)), 2_000_000);
        Assert.Equal(0UL, cert.GetDeposit(2_000_000, 500_000_000));
    }

    // ── A hash of another length is refused where it is given: bytes throw ArgumentException, hex throws FormatException ──

    [Theory]
    [InlineData(27)]
    public void AMintPolicyOfAnotherLengthThrowsAtTheCall(int length)
    {
        _ = Assert.Throws<ArgumentException>(() => MintBuilder.Create().AddToken(new PolicyId(new byte[length]), [0], 1));
        _ = Assert.Throws<FormatException>(() => MintBuilder.Create().AddToken(PolicyId.Parse(new string('A', length * 2)), "00", 1));
        _ = Assert.Throws<ArgumentException>(() => ((OutputValue)Lovelace.Create(2_000_000)).WithToken(new byte[length], [0], 1));
        _ = Assert.Throws<ArgumentException>(() => ((OutputValue)Lovelace.Create(2_000_000)).WithToken(new string('A', length * 2), "00", 1));
    }

    [Theory]
    [InlineData(31)]
    public void ADatumAuxiliaryOrScriptDataHashOfAnotherLengthThrowsAtTheCall(int length)
    {
        byte[] bytes = new byte[length];
        string hex = new('A', length * 2);
        _ = Assert.Throws<ArgumentException>(() => new OutputBuilder(FakeAddress, Lovelace.Create(2_000_000)).WithDatumHash(new DatumHash(bytes)));
        _ = Assert.Throws<FormatException>(() => new OutputBuilder(FakeAddress, Lovelace.Create(2_000_000)).WithDatumHash(DatumHash.Parse(hex)));
        _ = Assert.Throws<ArgumentException>(() => new TransactionBuilder().SetAuxiliaryDataHash(new Hash32(bytes)));
        _ = Assert.Throws<FormatException>(() => new TransactionBuilder().SetAuxiliaryDataHash(Hash32.Parse(hex)));
        _ = Assert.Throws<ArgumentException>(() => new TransactionBuilder().SetScriptDataHash(new Hash32(bytes)));
        _ = Assert.Throws<FormatException>(() => new TransactionBuilder().SetScriptDataHash(Hash32.Parse(hex)));
    }

    [Fact]
    public void ARequiredSignerOfAnotherLengthThrowsAtTheCall()
    {
        _ = SimpleBuilder().AddRequiredSigner(new KeyHash(new byte[28])).Build();
        _ = Assert.Throws<ArgumentException>(() => SimpleBuilder().AddRequiredSigner(new KeyHash(new byte[27])));
    }

    [Theory]
    [InlineData(31)]
    public void ATransactionIdOfAnotherLengthThrowsAtTheCall(int length)
    {
        string hex = new('A', length * 2);
        _ = Assert.Throws<FormatException>(() => new TransactionBuilder().AddInput(TxId.Parse(hex), 0));
        _ = Assert.Throws<FormatException>(() => new TransactionBuilder().AddCollateral(TxId.Parse(hex), 0));
        _ = Assert.Throws<FormatException>(() => new TransactionBuilder().AddReferenceInput(TxId.Parse(hex), 0));
    }

    private static TransactionBuilder SimpleBuilder() =>
        new TransactionBuilder().AddInput(MakeInput(0, 0)).AddOutput(MakeOutput(4_000_000)).SetFee(200_000);

    private static KeyValuePair<RedeemerKey, RedeemerValue> OnlyRedeemer(TransactionBuilder builder) =>
        Assert.Single(Assert.IsType<RedeemerMap>(builder.BuildInEra().Witnesses.Redeemers?.Value).Value);
}
