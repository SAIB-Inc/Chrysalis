using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Fees;
using Chrysalis.Codec;
using Xunit;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Test;

/// <summary>
/// A transaction that pays, withdraws or returns change on a network other than its provider's (or its own body's) is refused with a <see cref="TransactionRuleException"/> (the three cases below: the provider's network, a provider of an unknown network, a Byron output).
/// </summary>
public sealed class WrongNetworkTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    private const byte TestnetHeader = 0x60;
    private const byte MainnetHeader = 0x61;
    private const ulong Payment = 5_000_000;
    private const byte StakeHeader = 0xE0; // a stake address of a key hash, on a test network
    private const byte ScriptStakeHeader = 0xF0; // of a script hash

    // A Byron address's CBOR frame: a header read takes its first byte, type 8, never a network.
    private static readonly byte[] ByronAddress = [0x82, 0xD8, 0x18, 0x41, 0xA0, 0x1A, 0x00, 0x00, 0x00, 0x00];

    // The builder: the provider's network is the one the outputs must be on, in either direction.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Complete_RefusesAnOutputOnTheOtherNetwork(bool mainnetProvider)
    {
        (byte own, byte other) = Headers(mainnetProvider);
        ResolvedInput funds = Funds(own);
        TxBuilder builder = new TxBuilder(Provider(mainnetProvider ? NetworkType.Mainnet : NetworkType.Preprod, funds)).SetChangeAddress(Bech32(own))
            .AddUnspentOutputs([funds]).PayLovelace(Bech32(other), Payment);
        _ = await Assert.ThrowsAsync<TransactionRuleException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
    }

    // The template, which reaches the same check through its own finalizer.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Template_RefusesAnOutputOnTheOtherNetwork(bool mainnetProvider)
    {
        (byte own, byte other) = Headers(mainnetProvider);
        ResolvedInput funds = Funds(own);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(Provider(mainnetProvider ? NetworkType.Mainnet : NetworkType.Preprod, funds))
            .SetChangeAddress(Bech32(own)).AddStaticParty("payee", Bech32(other))
            .AddOutput((options, _) => { options.To = "payee"; options.Amount = Lovelace.Create(Payment); }).Build();
        _ = await Assert.ThrowsAsync<TransactionRuleException>(() => template(0, TestContext.Current.CancellationToken));
    }

    // The change address is checked as an address: the change output does not exist when the rule runs.
    [Fact]
    public async Task Complete_RefusesAChangeAddressOnTheOtherNetwork()
    {
        ResolvedInput funds = Funds(TestnetHeader);
        TxBuilder builder = new TxBuilder(Provider(NetworkType.Preprod, funds)).SetChangeAddress(Bech32(MainnetHeader))
            .AddUnspentOutputs([funds]).PayLovelace(Bech32(TestnetHeader), Payment);
        _ = await Assert.ThrowsAsync<TransactionRuleException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Complete_RefusesAWithdrawalAccountOnTheOtherNetwork()
    {
        ResolvedInput funds = Funds(TestnetHeader);
        TxBuilder builder = new TxBuilder(Provider(NetworkType.Preprod, funds)).SetChangeAddress(Bech32(TestnetHeader))
            .AddUnspentOutputs([funds]).AddWithdrawal("e1" + new string('3', 56), 2_000_000).PayLovelace(Bech32(TestnetHeader), Payment);
        _ = await Assert.ThrowsAsync<TransactionRuleException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
    }

    // The body's own network id is held to the provider's network.
    [Fact]
    public async Task Complete_RefusesABodyNetworkIdOnTheOtherNetwork()
    {
        ResolvedInput funds = Funds(TestnetHeader);
        TxBuilder builder = new TxBuilder(Provider(NetworkType.Preprod, funds)).SetChangeAddress(Bech32(TestnetHeader)).SetNetworkId(1)
            .AddUnspentOutputs([funds]).PayLovelace(Bech32(TestnetHeader), Payment);
        TransactionRuleException refusal = await Assert.ThrowsAsync<TransactionRuleException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Contains("The body's network id", refusal.Message, StringComparison.Ordinal);
    }

    // A collateral return that a pre-build hook sets is held to the provider's network as well.
    [Fact]
    public async Task Template_RefusesACollateralReturnOnTheOtherNetwork()
    {
        ResolvedInput funds = Funds(TestnetHeader);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(Provider(NetworkType.Preprod, funds))
            .SetChangeAddress(Bech32(TestnetHeader)).AddStaticParty("payee", Bech32(TestnetHeader))
            .AddPreBuildHook((builder, _, _) => builder.SetCollateralReturn(PostAlonzoTransactionOutput.Create(AddressBytes.Create(Shelley(MainnetHeader)), Lovelace.Create(Payment))))
            .AddOutput((options, _) => { options.To = "payee"; options.Amount = Lovelace.Create(Payment); }).Build();
        TransactionRuleException refusal = await Assert.ThrowsAsync<TransactionRuleException>(() => template(0, TestContext.Current.CancellationToken));
        Assert.Contains("The collateral return", refusal.Message, StringComparison.Ordinal);
    }

    // A provider of a network the library does not know holds the body's id, else the outputs and the change address to each other.
    [Fact]
    public async Task UnknownProvider_BodyIdZeroPayingAMainnetAddress_Throws()
    {
        ResolvedInput funds = Funds(TestnetHeader);
        TxBuilder builder = new TxBuilder(Provider(NetworkType.Unknown, funds)).SetChangeAddress(Bech32(TestnetHeader)).SetNetworkId(0)
            .AddUnspentOutputs([funds]).PayLovelace(Bech32(MainnetHeader), Payment);
        _ = await Assert.ThrowsAsync<TransactionRuleException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(TestnetHeader)]
    [InlineData(MainnetHeader)]
    public async Task UnknownProvider_NoBodyIdAndAgreeingOutputs_Pass(byte header)
    {
        ResolvedInput funds = Funds(TestnetHeader);
        TxBuilder builder = new TxBuilder(Provider(NetworkType.Unknown, funds)).SetChangeAddress(Bech32(header))
            .AddUnspentOutputs([funds]).PayLovelace(Bech32(header), Payment);
        _ = await builder.CompleteAsync(TestContext.Current.CancellationToken);
    }

    // A Byron output has no network to compare, so a draft that pays one beside a Shelley output of the body's own network id, or of no body id, is completed.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(null)]
    public async Task UnknownProvider_ByronOutputBesideAShelleyOne_Passes(int? bodyId)
    {
        byte shelley = bodyId == 0 ? TestnetHeader : MainnetHeader;
        ResolvedInput funds = Funds(TestnetHeader);
        TransactionBuilder draft = new TransactionBuilder().AddInput(funds.Outref)
            .AddOutput(new OutputBuilder(Shelley(shelley), Lovelace.Create(Payment))).AddOutput(new OutputBuilder(ByronAddress, Lovelace.Create(Payment)));
        if (bodyId is { } id)
        {
            _ = draft.SetNetworkId(id);
        }
        _ = await new TxBuilder(Provider(NetworkType.Unknown, funds)).SetChangeAddress(Bech32(shelley)).AddUnspentOutputs([funds])
            .CompleteAsync(draft, TestContext.Current.CancellationToken);
    }

    private static (byte Own, byte Other) Headers(bool mainnetProvider) => mainnetProvider ? (MainnetHeader, TestnetHeader) : (TestnetHeader, MainnetHeader);

    private static byte[] Shelley(byte header) => [header, .. new byte[28]];

    private static string Bech32(byte header) => WalletAddress.FromBytes(Shelley(header)).ToBech32();

    // The funds sit at the change address, which is where a template looks for them.
    private static ResolvedInput Funds(byte header) => new(TransactionInput.Create(new TxId([1, .. new byte[31]]), 0),
        PostAlonzoTransactionOutput.Create(AddressBytes.Create(Shelley(header)), Lovelace.Create(30_000_000)));

    private CliSnapshotProvider Provider(NetworkType network, ResolvedInput funds) => new(fixture.Pp(fixture.Row("F01")), [funds], network);

    // The refusals above name the rule, from Complete() and from a template.
    [Fact]
    public async Task Complete_NamesWrongNetworkAsTheRule()
    {
        ResolvedInput funds = Funds(TestnetHeader);
        TxBuilder builder = new TxBuilder(Provider(NetworkType.Preprod, funds)).SetChangeAddress(Bech32(TestnetHeader))
            .AddUnspentOutputs([funds]).PayLovelace(Bech32(MainnetHeader), Payment);
        TransactionRuleException refusal = await Assert.ThrowsAsync<TransactionRuleException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(TransactionRule.WrongNetwork, refusal.Rule);
    }

    [Fact]
    public async Task Template_NamesWrongNetworkAsTheRule()
    {
        ResolvedInput funds = Funds(TestnetHeader);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(Provider(NetworkType.Preprod, funds))
            .SetChangeAddress(Bech32(TestnetHeader)).AddStaticParty("payee", Bech32(MainnetHeader))
            .AddOutput((options, _) => { options.To = "payee"; options.Amount = Lovelace.Create(Payment); }).Build();
        TransactionRuleException refusal = await Assert.ThrowsAsync<TransactionRuleException>(() => template(0, TestContext.Current.CancellationToken));
        Assert.Equal(TransactionRule.WrongNetwork, refusal.Rule);
    }

    // A stake address (header type 14 for a key, 15 for a script) has no payment part: as the address of an output or of the change it is refused by name,
    // on the provider's own network too.
    [Theory]
    [InlineData(StakeHeader)]
    [InlineData(ScriptStakeHeader)]
    public async Task Complete_RefusesAnOutputToAStakeAddress(byte header)
    {
        ResolvedInput funds = Funds(TestnetHeader);
        TxBuilder builder = new TxBuilder(Provider(NetworkType.Preprod, funds)).SetChangeAddress(Bech32(TestnetHeader))
            .AddUnspentOutputs([funds]).PayLovelace(Bech32(header), Payment);
        TransactionRuleException refusal = await Assert.ThrowsAsync<TransactionRuleException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(TransactionRule.AddressWithoutPaymentPart, refusal.Rule);
        Assert.StartsWith("Output 0 is a stake address", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Complete_RefusesAStakeChangeAddress()
    {
        ResolvedInput funds = Funds(TestnetHeader);
        TxBuilder builder = new TxBuilder(Provider(NetworkType.Preprod, funds)).SetChangeAddress(Bech32(StakeHeader))
            .AddUnspentOutputs([funds]).PayLovelace(Bech32(TestnetHeader), Payment);
        TransactionRuleException refusal = await Assert.ThrowsAsync<TransactionRuleException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(TransactionRule.AddressWithoutPaymentPart, refusal.Rule);
        Assert.StartsWith("The change address is a stake address", refusal.Message, StringComparison.Ordinal);
    }

    // A Byron address has a payment part of its own: the draft that pays one is completed, and the same draft paying a stake address in its place is refused.
    [Fact]
    public async Task Complete_TakesAByronOutputWhereAStakeOneIsRefused()
    {
        ResolvedInput funds = Funds(TestnetHeader);
        TransactionBuilder Draft(byte[] address) => new TransactionBuilder().AddInput(funds.Outref).AddOutput(new OutputBuilder(address, Lovelace.Create(Payment)));
        _ = await new TxBuilder(Provider(NetworkType.Preprod, funds)).SetChangeAddress(Bech32(TestnetHeader)).AddUnspentOutputs([funds])
            .CompleteAsync(Draft(ByronAddress), TestContext.Current.CancellationToken);
        TransactionRuleException refusal = await Assert.ThrowsAsync<TransactionRuleException>(() => new TxBuilder(Provider(NetworkType.Preprod, funds))
            .SetChangeAddress(Bech32(TestnetHeader)).AddUnspentOutputs([funds]).CompleteAsync(Draft(Shelley(StakeHeader)), TestContext.Current.CancellationToken));
        Assert.Equal(TransactionRule.AddressWithoutPaymentPart, refusal.Rule);
    }
}
