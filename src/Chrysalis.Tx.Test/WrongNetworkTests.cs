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

    // Validate: it has no provider, so it holds the outputs to the body's own network id, and reports the one disagreement once.
    [Fact]
    public void Validate_ReportsAnOutputOnTheOtherNetworkOnce()
    {
        int without = TransactionValidator.Validate(Low(0)).Count;
        int with = TransactionValidator.Validate(Low(0, Shelley(MainnetHeader))).Count;
        Assert.Equal(without + 1, with);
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

    // Validate holds the collateral return to the body's own network id as well.
    [Fact]
    public void Validate_ReportsACollateralReturnOnTheOtherNetworkOnce()
    {
        int without = TransactionValidator.Validate(Low(0)).Count;
        TransactionBuilder returning = Low(0).SetCollateralReturn(PostAlonzoTransactionOutput.Create(AddressBytes.Create(Shelley(MainnetHeader)), Lovelace.Create(Payment)));
        Assert.Equal(without + 1, TransactionValidator.Validate(returning).Count);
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

    // A Byron output has no network to compare, so it adds no finding beside a Shelley output of the body's own network, or beside one with no body id.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(null)]
    public void ByronOutput_AddsNoFindingOnAnyNetwork(int? bodyId)
    {
        byte shelley = bodyId == 0 ? TestnetHeader : MainnetHeader;
        int without = TransactionValidator.Validate(Low(bodyId, Shelley(shelley))).Count;
        int with = TransactionValidator.Validate(Low(bodyId, Shelley(shelley), ByronAddress)).Count;
        Assert.Equal(without, with);
    }

    private static (byte Own, byte Other) Headers(bool mainnetProvider) => mainnetProvider ? (MainnetHeader, TestnetHeader) : (TestnetHeader, MainnetHeader);

    private static byte[] Shelley(byte header) => [header, .. new byte[28]];

    private static string Bech32(byte header) => WalletAddress.FromBytes(Shelley(header)).ToBech32();

    // The funds sit at the change address, which is where a template looks for them.
    private static ResolvedInput Funds(byte header) => new(TransactionInput.Create(new TxId([1, .. new byte[31]]), 0),
        PostAlonzoTransactionOutput.Create(AddressBytes.Create(Shelley(header)), Lovelace.Create(30_000_000)));

    private CliSnapshotProvider Provider(NetworkType network, ResolvedInput funds) => new(fixture.Pp(fixture.Row("F01")), [funds], network);

    // A low builder with an input, a fee, the body's network id when there is one, and a plain 5 ADA output for each address given (well above any minimum).
    private TransactionBuilder Low(int? bodyId, params byte[][] outputs)
    {
        TransactionBuilder builder = TransactionBuilder.Create(fixture.Pp(fixture.Row("F01"))).AddInput(Funds(TestnetHeader).Outref).SetFee(200_000);
        if (bodyId is { } id)
        {
            _ = builder.SetNetworkId(id);
        }
        foreach (byte[] address in outputs)
        {
            _ = builder.AddOutput(new OutputBuilder(address, Lovelace.Create(Payment)));
        }
        return builder;
    }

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
}
