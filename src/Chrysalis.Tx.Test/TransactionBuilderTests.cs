using Chrysalis.Codec.Extensions.Cardano.Core.Certificates;
using Chrysalis.Codec.Extensions.Cardano.Core.Common;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Builders;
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
            Address.Create(FakeAddress),
            Lovelace.Create(lovelace),
            null);

    private static PlutusV3Script MakeScript()
    {
        byte[] bytes = new byte[32];
        bytes[0] = 0xAA;
        return PlutusV3Script.Create(24, bytes);
    }

    private static StakeRegistration MakeCertificate() =>
        StakeRegistration.Create(0, Credential.Create(0, new Hash28(new byte[28])));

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

        // Build() should auto-integrate
        _ = builder.Build();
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

    // ── AddCertificate with script ──

    [Fact]
    public void AddCertificateWithScriptAutoTracksRedeemer()
    {
        TransactionBuilder builder = new();
        PlutusV3Script script = MakeScript();

        builder.AddCertificate(MakeCertificate(), script, PlutusInt.Create(0));

        Assert.True(builder.RedeemerSet.HasRedeemers);
        Assert.NotNull(builder.Certificates);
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

    // ── AddMetadata ──

    [Fact]
    public void AddMetadataIntegratesIntoAuxiliaryData()
    {
        TransactionBuilder builder = new();

        builder
            .AddInput(MakeInput(0, 0))
            .AddOutput(MakeOutput(4_000_000))
            .SetFee(200_000)
            .AddMetadata(674, MetadataText.Create("test message"));

        PostMaryTransaction tx = builder.Build();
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
            .AddMetadata(674, MetadataText.Create("msg"))
            .AddMetadata(721, MetadataText.Create("nft"));

        PostMaryTransaction tx = builder.Build();
        Assert.NotNull(tx.AuxiliaryData);
    }

    // ── Certificate Deposit/Refund ──

    private static readonly byte[] FakeCredentialHash = new byte[28];

    [Fact]
    public void GetDeposit_RegCert_ReturnsCoinValue()
    {
        // Conway RegCert (tag 7) carries deposit in the certificate itself
        Certificate cert = RegCert.Create(7, Credential.Create(0, new Hash28(FakeCredentialHash)), 2_000_000);
        Assert.Equal(2_000_000UL, cert.GetDeposit(2_000_000, 500_000_000));
    }

    [Fact]
    public void GetDeposit_StakeRegistration_ReturnsKeyDeposit()
    {
        // Legacy StakeRegistration uses protocol parameter keyDeposit
        Certificate cert = StakeRegistration.Create(0, Credential.Create(0, new Hash28(FakeCredentialHash)));
        Assert.Equal(2_000_000UL, cert.GetDeposit(2_000_000, 500_000_000));
    }

    [Fact]
    public void GetDeposit_StakeDelegation_ReturnsZero()
    {
        // Non-registration certs return 0 deposit
        Certificate cert = StakeDelegation.Create(2, Credential.Create(0, new Hash28(FakeCredentialHash)), new PoolId(new byte[28]));
        Assert.Equal(0UL, cert.GetDeposit(2_000_000, 500_000_000));
    }

    [Fact]
    public void GetRefund_UnRegCert_ReturnsCoinValue()
    {
        // Conway UnRegCert (tag 8) carries refund in the certificate
        Certificate cert = UnRegCert.Create(8, Credential.Create(0, new Hash28(FakeCredentialHash)), 2_000_000);
        Assert.Equal(2_000_000UL, cert.GetRefund(2_000_000, 500_000_000));
    }

    [Fact]
    public void GetRefund_StakeDeregistration_ReturnsKeyDeposit()
    {
        // Legacy StakeDeregistration refunds keyDeposit from protocol params
        Certificate cert = StakeDeregistration.Create(1, Credential.Create(0, new Hash28(FakeCredentialHash)));
        Assert.Equal(2_000_000UL, cert.GetRefund(2_000_000, 500_000_000));
    }

    [Fact]
    public void GetRefund_PoolRetirement_ReturnsZero()
    {
        // The pool deposit is returned at the retirement epoch, not in the transaction.
        Certificate cert = PoolRetirement.Create(4, new PoolId(FakeCredentialHash), 10);
        Assert.Equal(0UL, cert.GetRefund(2_000_000, 500_000_000));
    }

    [Fact]
    public void GetRefund_RegCert_ReturnsZero()
    {
        // Registration certs do not produce refunds
        Certificate cert = RegCert.Create(7, Credential.Create(0, new Hash28(FakeCredentialHash)), 2_000_000);
        Assert.Equal(0UL, cert.GetRefund(2_000_000, 500_000_000));
    }

    [Fact]
    public void GetDeposit_UnRegCert_ReturnsZero()
    {
        // Deregistration certs do not require deposits
        Certificate cert = UnRegCert.Create(8, Credential.Create(0, new Hash28(FakeCredentialHash)), 2_000_000);
        Assert.Equal(0UL, cert.GetDeposit(2_000_000, 500_000_000));
    }

    // ── A hash of another length is refused where it is given (X18): bytes throw ArgumentException, hex throws FormatException ──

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
        _ = Assert.Throws<ArgumentException>(() => new OutputBuilder(FakeAddress, Lovelace.FromAmount(2_000_000)).WithDatumHash(new DatumHash(bytes)));
        _ = Assert.Throws<FormatException>(() => new OutputBuilder(FakeAddress, Lovelace.FromAmount(2_000_000)).WithDatumHash(DatumHash.Parse(hex)));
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
}
