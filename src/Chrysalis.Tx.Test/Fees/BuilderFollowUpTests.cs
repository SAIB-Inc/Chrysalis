using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Cli;
using Chrysalis.Tx.Test.Providers;
using Xunit;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Test.Fees;

public sealed class BuilderFollowUpTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TemplateNeverSelectsAnExcludedUtxo(bool needed)
    {
        ResolvedInput excluded = CoinSelectionTests.MakeUtxo(1, 30_000_000);
        ResolvedInput small = CoinSelectionTests.MakeUtxo(2, 20_000_000);
        CliSnapshotProvider provider = new(KoiosTests.Vectors.Value.Parameters(CliVectors.G1), [excluded, small]);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(provider)
            .SetChangeAddress(CliSnapshotProvider.Bech32(small.Output))
            .ExcludeUtxo(excluded.Outref)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(needed ? 25_000_000UL : 2_000_000UL); })
            .Build();

        if (needed)
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template(0, TestContext.Current.CancellationToken));
            Assert.StartsWith("Insufficient spending funds: ", error.Message, StringComparison.Ordinal);
            return;
        }

        PostMaryTransaction tx = Assert.IsType<PostMaryTransaction>((await template(0, TestContext.Current.CancellationToken)).Value);
        TransactionInput input = Assert.Single(tx.Body.Inputs);
        Assert.Equal((small.Outref.TransactionId.ToString(), small.Outref.Index),
            (input.TransactionId.ToString(), input.Index));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AHookSpendsAWalletUtxoOnlyWhenItIsExcluded(bool excluded)
    {
        ResolvedInput hooked = CoinSelectionTests.MakeUtxo(1, 30_000_000);
        ResolvedInput other = CoinSelectionTests.MakeUtxo(2, 20_000_000);
        CliSnapshotProvider provider = new(KoiosTests.Vectors.Value.Parameters(CliVectors.G1), [hooked, other]);
        TransactionTemplateBuilder<int> builder = TransactionTemplateBuilder.Create<int>(provider)
            .SetChangeAddress(CliSnapshotProvider.Bech32(hooked.Output))
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .AddPreBuildHook((transaction, _, _) => transaction.AddInput(hooked.Outref));
        if (excluded)
        {
            _ = builder.ExcludeUtxo(hooked.Outref);
        }
        TransactionTemplate<int> template = builder.Build();
        string hookedId = hooked.Outref.TransactionId.ToString();
        if (!excluded)
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template(0, TestContext.Current.CancellationToken));
            Assert.Equal($"Duplicate spending input {hookedId}#{hooked.Outref.Index}.", error.Message);
            return;
        }

        PostMaryTransaction tx = Assert.IsType<PostMaryTransaction>((await template(0, TestContext.Current.CancellationToken)).Value);
        (string Id, ulong Index)[] expected = [(hookedId, hooked.Outref.Index), (other.Outref.TransactionId.ToString(), other.Outref.Index)];
        Assert.Equal(expected.Order(), tx.Body.Inputs.Select(input => (input.TransactionId.ToString(), input.Index)).Order());
        Assert.Equal(50_000_000UL, tx.Body.Outputs.Aggregate(tx.Body.Fee, (sum, output) => sum + output.Amount.Lovelace));
        Assert.Equal(1, provider.UtxoQueries);
        Assert.Equal(0, provider.OutrefQueries);
    }

    [Fact]
    public async Task TemplateNeverTakesAnExcludedUtxoAsCollateral()
    {
        byte[] hash = [.. Enumerable.Repeat((byte)0x0C, 28)];
        ResolvedInput excluded = CoinSelectionTests.MakeUtxo(1, 30_000_000);
        ResolvedInput small = CoinSelectionTests.MakeUtxo(2, 20_000_000);
        CliSnapshotProvider provider = new(KoiosTests.Vectors.Value.Parameters(CliVectors.G1), [excluded, small]);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(provider)
            .SetChangeAddress(CliSnapshotProvider.Bech32(small.Output))
            .ExcludeUtxo(excluded.Outref)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .AddCertificate((options, _) =>
            {
                options.Certificate = StakeDelegation.Create(Credential.Create(1, new Hash28(hash)), new PoolId(hash));
                options.RedeemerData = PlutusInt.Create(3);
            })
            .Build(eval: false);

        PostMaryTransaction tx = Assert.IsType<PostMaryTransaction>((await template(0, TestContext.Current.CancellationToken)).Value);

        TransactionInput collateral = Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value);
        Assert.Equal(0, TxBuilder.InputComparer.Compare(small.Outref, collateral));
    }

    // Built without evaluation, a certificate's redeemer carries the same placeholder units as any other unmeasured redeemer, for the caller to replace.
    [Fact]
    public async Task ACertificateRedeemerBuiltWithoutEvaluationCarriesThePlaceholderUnits()
    {
        byte[] hash = [.. Enumerable.Repeat((byte)0x0C, 28)];
        ResolvedInput funds = CoinSelectionTests.MakeUtxo(2, 20_000_000);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(KoiosTests.Vectors.Value.Parameters(CliVectors.G1), [funds]))
            .SetChangeAddress(CliSnapshotProvider.Bech32(funds.Output))
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .AddCertificate((options, _) =>
            {
                options.Certificate = StakeDelegation.Create(Credential.Create(1, new Hash28(hash)), new PoolId(hash));
                options.RedeemerData = PlutusInt.Create(3);
            })
            .Build(eval: false);

        PostMaryTransaction tx = Assert.IsType<PostMaryTransaction>((await template(0, TestContext.Current.CancellationToken)).Value);
        RedeemerMap redeemers = Assert.IsType<RedeemerMap>(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).Redeemers?.Value);
        ExUnits units = Assert.Single(redeemers.Value).Value.ExUnits;
        Assert.Equal((TxBuilder.PlaceholderExUnits.Mem, TxBuilder.PlaceholderExUnits.Steps), (units.Mem, units.Steps));
    }

    [Theory]
    [InlineData("10", 56)]
    [InlineData("30", 56)]
    [InlineData("70", 28)]
    public async Task AScriptPartyIsRefusedByNameAsARequiredSigner(string header, int hashBytes)
    {
        ResolvedInput funds = CoinSelectionTests.MakeUtxo(1, 30_000_000);
        CliSnapshotProvider provider = new(KoiosTests.Vectors.Value.Parameters(CliVectors.G1), [funds]);
        string vault = WalletAddress.FromBytes(Convert.FromHexString(header + new string('c', hashBytes * 2))).ToBech32();
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(provider)
            .SetChangeAddress(CliSnapshotProvider.Bech32(funds.Output))
            .AddStaticParty("vault", vault)
            .AddRequiredSigner("vault")
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .Build();

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template(0, TestContext.Current.CancellationToken));

        Assert.Equal("The required signer \"vault\" is at a script address, which holds no key to sign.", error.Message);
    }

    [Fact]
    public async Task ScriptDeregistrationWithAStatedDepositCarriesItsRedeemer()
    {
        const ulong statedDeposit = 3_000_000;
        ExUnitsResult units = new(300_000, 500_000);
        Script script = TestScripts.ValidityRange;
        ProtocolParams parameters = KoiosTests.Vectors.Value.Parameters(CliVectors.G1) with { KeyDeposit = 2_000_000 };
        CliSnapshotProvider provider = new(parameters, [SlotNetworkConfigTests.Funds, SlotNetworkConfigTests.Collateral]);
        PostMaryTransaction tx = Assert.IsType<PostMaryTransaction>((await new TxBuilder(provider)
            .AddInput(SlotNetworkConfigTests.Funds)
            .SetChangeAddress(BlockfrostTests.Address)
            .PayLovelace(BlockfrostTests.Address, 2_000_000)
            .ProvideCollateral([SlotNetworkConfigTests.Collateral])
            .UseEvaluator((_, _, _) => Task.FromResult<IReadOnlyList<EvaluationResult>>([new(2, 0, units)]))
            .AddDeregisterStake(Credential.Create(1, new Hash28(script.Hash().AsSpan())), statedDeposit, script, PlutusInt.Create(42))
            .CompleteAsync(TestContext.Current.CancellationToken)).Value);

        Certificate certificate = Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Certificates!.Value);
        Assert.Equal(statedDeposit, Assert.IsType<UnRegCert>(certificate.Value).Coin);
        Assert.Equal(13_000_000UL, tx.Body.Outputs.Aggregate(tx.Body.Fee, (sum, output) => sum + output.Amount.Lovelace));
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value);
        RedeemerMap redeemers = Assert.IsType<RedeemerMap>(witnesses.Redeemers?.Value);
        KeyValuePair<RedeemerKey, RedeemerValue> redeemer = Assert.Single(redeemers.Value);
        Assert.Equal((2, 0UL), (redeemer.Key.Tag, redeemer.Key.Index));
        Assert.Equal("182a", Convert.ToHexStringLower(redeemer.Value.Data.Raw.Span));
        Assert.Equal((units.Mem, units.Steps), (redeemer.Value.ExUnits.Mem, redeemer.Value.ExUnits.Steps));
        Assert.Equal(script.Bytes().ToArray(), Assert.Single(witnesses.PlutusV3Scripts!.Value).ToArray());
    }
}
