using System.Globalization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Cli;
using Chrysalis.Tx.Test.Providers;
using Chrysalis.Tx.Utils;
using Chrysalis.Codec;
using Xunit;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Test;

public sealed class SlotNetworkConfigTests
{
    internal static readonly ResolvedInput Funds = Utxo(0, 10_000_000);
    internal static readonly ResolvedInput Collateral = Utxo(1, 5_000_000);

    // Times from Pallas's well-known networks (pallas-traverse wellknown.rs): 20-second Byron slots, then 1-second slots.
    [Theory]
    [InlineData(NetworkType.Mainnet, 0UL, "2017-09-23T21:44:51Z")]
    [InlineData(NetworkType.Mainnet, 4_492_800UL, "2020-07-29T21:44:51Z")]
    [InlineData(NetworkType.Preprod, 0UL, "2022-06-01T00:00:00Z")]
    [InlineData(NetworkType.Preprod, 86_399UL, "2022-06-20T23:59:40Z")]
    [InlineData(NetworkType.Preview, 0UL, "2022-10-25T00:00:00Z")]
    public void BuiltInProfilesConvertEveryEraBothWays(NetworkType network, ulong slot, string time)
    {
        SlotNetworkConfig config = SlotNetworkConfig.FromNetworkType(network);
        DateTimeOffset expected = DateTimeOffset.Parse(time, CultureInfo.InvariantCulture);
        Assert.Equal(expected.UtcDateTime, SlotUtil.GetUtcTimeFromSlot(config, slot));
        Assert.Equal(slot, SlotUtil.GetSlotFromUtcTime(config, expected.UtcDateTime));
        Assert.Equal(expected.ToUnixTimeSeconds(), SlotUtil.GetPosixTimeSecondsFromSlot(config, slot));
    }

    [Theory]
    [InlineData(NetworkType.Testnet)]
    [InlineData(NetworkType.Unknown)]
    public void NetworksWithoutABuiltInProfileThrow(NetworkType network) =>
        Assert.Throws<SlotConversionException>(() => SlotNetworkConfig.FromNetworkType(network));

    [Fact]
    public async Task WithoutAProfileOnlyValidityBoundsFailWithTheTypedError()
    {
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();
        CliSnapshotProvider provider = new(KoiosTests.Vectors.Value.Parameters(CliVectors.G1), [], NetworkType.Testnet);
        await Assert.ThrowsAsync<OperationCanceledException>(() => ((ICardanoDataProvider)provider).GetSlotNetworkConfigAsync(cancelled.Token));
        _ = await Builder(provider).PayLovelace(BlockfrostTests.Address, 2_000_000).CompleteAsync(TestContext.Current.CancellationToken);
        Script policy = PlutusV3Script.Create(TestScripts.Wrap("(program 1.0.0 (lam ctx (con unit ())))"));
        _ = await Builder(provider).AddMint(PolicyId.Parse(policy.HashHex()), new() { ["00"] = 1 }, policy, PlutusInt.Create(0)).CompleteAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<SlotConversionException>(() =>
            Builder(provider).AddMint(PolicyId.Parse(policy.HashHex()), new() { ["00"] = 1 }, policy, PlutusInt.Create(0)).SetValidFrom(1).CompleteAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AProfileConvertsOnlyBetweenItsStartAndItsEnd()
    {
        DateTime start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SlotNetworkConfig config = new(start, [new(0, 20_000), new(10, 100)], endSlot: 50);
        Assert.Equal(start.AddSeconds(180), SlotUtil.GetUtcTimeFromSlot(config, 9));
        Assert.Equal(start.AddMilliseconds(203_900), SlotUtil.GetUtcTimeFromSlot(config, 49));
        Assert.Equal(9UL, SlotUtil.GetSlotFromUtcTime(config, start.AddMilliseconds(199_999)));
        Assert.Equal(49UL, SlotUtil.GetSlotFromUtcTime(config, start.AddMilliseconds(203_999)));
        Assert.Throws<SlotConversionException>(() => SlotUtil.GetUtcTimeFromSlot(config, 50));
        Assert.Throws<SlotConversionException>(() => SlotUtil.GetSlotFromUtcTime(config, start.AddSeconds(204)));
        Assert.Throws<SlotConversionException>(() => SlotUtil.GetSlotFromUtcTime(config, start.AddMilliseconds(-1)));
        Assert.Throws<SlotConversionException>(() => SlotUtil.GetUtcTimeFromSlot(config, ulong.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SlotNetworkConfig(start, [new(0, 20_000), new(10, 100)], endSlot: 9));
        Assert.Equal(10UL, new SlotNetworkConfig(start, [new(0, 20_000), new(10, 100)], endSlot: 10).EndSlot);
        SlotNetworkConfig overflows = new(start, [new(0, uint.MaxValue)], endSlot: 1_000_000);
        Assert.Equal("Slot 100000 is out of range.", Assert.Throws<SlotConversionException>(() => SlotUtil.GetUtcTimeFromSlot(overflows, 100_000)).Message);
        // A system start one tick past a whole millisecond keeps its tick, and slots convert back to themselves.
        SlotNetworkConfig ticks = new(start.AddTicks(1), [new(0, 1_000)]);
        Assert.Equal(start.AddTicks(1), SlotUtil.GetUtcTimeFromSlot(ticks, 0));
        Assert.Equal(0UL, SlotUtil.GetSlotFromUtcTime(ticks, SlotUtil.GetUtcTimeFromSlot(ticks, 0)));
        Assert.Equal(5UL, SlotUtil.GetSlotFromUtcTime(ticks, SlotUtil.GetUtcTimeFromSlot(ticks, 5)));
        // A slot beyond the range of DateTimeOffset is the typed error, whole ulong range included.
        Assert.Throws<SlotConversionException>(() => SlotUtil.GetUtcTimeFromSlot(ticks, ulong.MaxValue));
        Assert.Throws<SlotConversionException>(() => SlotUtil.GetPosixTimeSecondsFromSlot(ticks, ulong.MaxValue));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1/1000")]
    [InlineData("0/0")]
    [InlineData("0/1000 10/1000 5/1000")]
    [InlineData("0/4294967296")]
    public void AProfileRefusesErasItCannotUse(string eras) =>
        Assert.ThrowsAny<ArgumentException>(() => new SlotNetworkConfig(DateTimeOffset.UnixEpoch, [.. eras.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(era => era.Split('/')).Select(era => new SlotEra(ulong.Parse(era[0], CultureInfo.InvariantCulture), ulong.Parse(era[1], CultureInfo.InvariantCulture)))]));

    private static TxBuilder Builder(ICardanoDataProvider provider) =>
        new TxBuilder(provider).AddUnspentOutputs([Funds]).ProvideCollateral([Collateral]).SetChangeAddress(BlockfrostTests.Address);

    private static ResolvedInput Utxo(ulong index, ulong lovelace) => new(TransactionInput.Create(new TxId((byte[])[.. Enumerable.Repeat((byte)0x31, 32)]), index),
        PostAlonzoTransactionOutput.Create(new AddressBytes(WalletAddress.FromBech32(BlockfrostTests.Address).ToBytes()), Lovelace.Create(lovelace)));
}
