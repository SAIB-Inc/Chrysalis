using System.Reflection;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Xunit;
using VmData = Chrysalis.Plutus.Types.PlutusData;

namespace Chrysalis.Tx.Test;

/// <summary>
/// Pins at build the members of ScriptContextBuilder that the devnet tests reach by reflection (DEVNET-RC D7 (a), IT's DevnetContextAccess): a changed signature breaks this project's
/// build, and the names and parameter types the devnet tests look up still resolve. A changed meaning with the same signature shows only in a devnet run.
/// </summary>
public sealed class DevnetContextPinTests
{
    private static readonly TxInfo BuildTxInfo = ScriptContextBuilder.BuildLegacyTxInfo;
    private static readonly Arguments LegacyArguments = ScriptContextBuilder.LegacyArguments;
    private static readonly IComparer<ReadOnlyMemory<byte>> ByBytes = ByteMemoryComparer.Instance;
    private static readonly IComparer<ReadOnlyMemory<byte>> ByAccount = RewardAccountComparer.Instance;

    private delegate VmData TxInfo(int language, ConwayTransactionBody body, PostAlonzoTransactionWitnessSet witnesses, IReadOnlyList<ResolvedInput> utxos, SlotNetworkConfig? slots,
        List<(TransactionInput Input, TransactionOutput Output)> inputs, List<(PolicyId PolicyId, TokenBundleMint Bundle)>? mint, List<Certificate> certificates,
        List<(RewardAccount Account, ulong Coin)> withdrawals, List<RedeemerInfo> redeemers);

    private delegate List<VmData> Arguments(int language, VmData txInfo, RedeemerInfo redeemer, VmData? datum, List<(TransactionInput Input, TransactionOutput Output)> inputs,
        List<(PolicyId PolicyId, TokenBundleMint Bundle)>? mint, List<Certificate> certificates, List<(RewardAccount Account, ulong Coin)> withdrawals);

    [Fact]
    public void TheMembersTheDevnetTestsReachByNameResolveToTheTypedOnes()
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        Assert.Equal(BuildTxInfo.Method, typeof(ScriptContextBuilder).GetMethod("BuildLegacyTxInfo", flags));
        Assert.Equal(LegacyArguments.Method, typeof(ScriptContextBuilder).GetMethod("LegacyArguments", flags));
        Assert.Same(ByBytes, typeof(ScriptContextBuilder).Assembly.GetType("Chrysalis.Tx.Extensions.ByteMemoryComparer")!.GetField("Instance")!.GetValue(null));
        Assert.Same(ByAccount, typeof(ScriptContextBuilder).Assembly.GetType("Chrysalis.Tx.Extensions.RewardAccountComparer")!.GetField("Instance")!.GetValue(null));
    }
}
