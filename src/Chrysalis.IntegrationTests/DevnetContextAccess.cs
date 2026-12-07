using System.Reflection;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using SAIB.Cbor.Serialization;
using Xunit;
using VmBytes = Chrysalis.Plutus.Types.PlutusDataByteString;
using VmConstr = Chrysalis.Plutus.Types.PlutusDataConstr;
using VmData = Chrysalis.Plutus.Types.PlutusData;
using VmInt = Chrysalis.Plutus.Types.PlutusDataInteger;
using VmList = Chrysalis.Plutus.Types.PlutusDataList;
using VmMap = Chrysalis.Plutus.Types.PlutusDataMap;
using VmReader = Chrysalis.Plutus.Cbor.CborReader;

namespace Chrysalis.IntegrationTests;

/// <summary>What the node's failure blob names (A20): the script's language (0, 1 or 2) and bytes and the arguments it was run with. Held in memory only (plan 5.1 rule 3).</summary>
internal sealed record Blob(ulong Language, byte[] Script, List<VmData> Arguments);

/// <summary>
/// How an RC test reaches Chrysalis's V1 and V2 contexts, which are internal (plan 5.5, D7 (a)): by reflection, with the prelude TranslationGoldenTests uses.
/// Chrysalis.Tx.Test's DevnetContextPinTests assigns the same members to typed delegates, so a changed signature breaks its build.
/// </summary>
internal static class DevnetContextAccess
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Static;
    private static readonly TxInfo BuildTxInfo = typeof(ScriptContextBuilder).GetMethod("BuildLegacyTxInfo", Flags)!.CreateDelegate<TxInfo>();
    private static readonly Arguments LegacyArguments = typeof(ScriptContextBuilder).GetMethod("LegacyArguments", Flags)!.CreateDelegate<Arguments>();
    private static readonly IComparer<ReadOnlyMemory<byte>> ByBytes = Instance("ByteMemoryComparer");
    private static readonly IComparer<ReadOnlyMemory<byte>> ByAccount = Instance("RewardAccountComparer");

    private delegate VmData TxInfo(int language, ConwayTransactionBody body, PostAlonzoTransactionWitnessSet witnesses, IReadOnlyList<ResolvedInput> utxos, SlotNetworkConfig? slots,
        List<(TransactionInput Input, TransactionOutput Output)> inputs, List<(PolicyId PolicyId, TokenBundleMint Bundle)>? mint, List<Certificate> certificates,
        List<(RewardAccount Account, ulong Coin)> withdrawals, List<RedeemerInfo> redeemers);

    private delegate List<VmData> Arguments(int language, VmData txInfo, RedeemerInfo redeemer, VmData? datum, List<(TransactionInput Input, TransactionOutput Output)> inputs,
        List<(PolicyId PolicyId, TokenBundleMint Bundle)>? mint, List<Certificate> certificates, List<(RewardAccount Account, ulong Coin)> withdrawals);

    // The arguments Chrysalis gives a V1 or V2 script for the transaction's spend redeemer: datum, redeemer and context.
    internal static List<VmData> ChrysalisArguments(int language, PostMaryTransaction transaction, IReadOnlyList<ResolvedInput> utxos, SlotNetworkConfig slots, PlutusData datum)
    {
        ArgumentNullException.ThrowIfNull(utxos);
        ConwayTransactionBody body = Assert.IsType<ConwayTransactionBody>(transaction.Body.Value);
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(transaction.Witnesses.Value);
        List<(TransactionInput, TransactionOutput)> inputs = [.. body.Inputs.OrderBy(i => new ReadOnlyMemory<byte>([.. i.TransactionId.AsSpan()]), ByBytes).ThenBy(i => i.Index)
            .Select(i => (i, utxos.Single(u => u.Outref.Index == i.Index && u.Outref.TransactionId == i.TransactionId).Output))];
        List<(PolicyId, TokenBundleMint)>? mint = body.Mint is { } m ? [.. m.Value.OrderBy(p => p.Key).Select(p => (p.Key, p.Value))] : null;
        List<Certificate> certificates = body.Certificates is { } c ? [.. c] : [];
        List<(RewardAccount, ulong)> withdrawals = body.Withdrawals is { } w ? [.. w.Value.OrderBy(p => p.Key.Value, ByAccount).Select(p => (p.Key, p.Value))] : [];
        List<RedeemerInfo> redeemers = ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers);
        VmData info = BuildTxInfo(language, body, witnesses, utxos, slots, inputs, mint, certificates, withdrawals, redeemers);
        return LegacyArguments(language, info, redeemers.Single(r => r.Tag == 0), ScriptContextBuilder.CodecPlutusDataToVm(datum), inputs, mint, certificates, withdrawals);
    }

    // Reads the node's failure blob (A20): [protocol version, [language, script], arguments, units, cost model].
    internal static Blob ReadBlob(byte[] blob)
    {
        CborReader reader = new(blob);
        reader.ReadBeginArray();
        Assert.Equal(5, reader.ReadSize());
        _ = reader.ReadUInt64();
        reader.ReadBeginArray();
        Assert.Equal(2, reader.ReadSize());
        ulong language = reader.ReadUInt64();
        byte[] script = reader.ReadByteStringToArray();
        reader.ReadBeginArray();
        int count = reader.ReadSize();
        List<VmData> arguments = [];
        while (count < 0 ? reader.Buffer[0] != 0xFF : arguments.Count < count)
        {
            byte[] item = [.. reader.ReadDataItem()];
            arguments.Add(VmReader.DecodePlutusData(item));
        }
        return new Blob(language, script, arguments);
    }

    // Where two Plutus data differ: the path of indexes (a map's entries are keys at even and values at odd places) and the two node kinds, never a value (plan 5.1 rule 5). Null when equal.
    internal static (int[] Path, string Kinds)? Difference(VmData expected, VmData actual)
    {
        if (expected is VmConstr ec && actual is VmConstr ac && ec.Tag == ac.Tag && ec.Fields.Length == ac.Fields.Length)
        {
            return Inner(ec.Fields, ac.Fields);
        }
        if (expected is VmList el && actual is VmList al && el.Values.Length == al.Values.Length)
        {
            return Inner(el.Values, al.Values);
        }
        if (expected is VmMap em && actual is VmMap am && em.Entries.Length == am.Entries.Length)
        {
            return Inner([.. em.Entries.SelectMany(entry => (VmData[])[entry.Key, entry.Value])], [.. am.Entries.SelectMany(entry => (VmData[])[entry.Key, entry.Value])]);
        }
        bool same = (expected is VmInt ei && actual is VmInt ai && ei.Value == ai.Value) || (expected is VmBytes eb && actual is VmBytes ab && eb.Value.Span.SequenceEqual(ab.Value.Span));
        if (same)
        {
            return null;
        }
        return ([], Kind(expected) + " vs " + Kind(actual));
    }

    private static (int[] Path, string Kinds)? Inner(IReadOnlyList<VmData> expected, IReadOnlyList<VmData> actual)
    {
        for (int index = 0; index < expected.Count; index++)
        {
            if (Difference(expected[index], actual[index]) is { } found)
            {
                return ([index, .. found.Path], found.Kinds);
            }
        }
        return null;
    }

    private static string Kind(VmData data) => data switch
    {
        VmConstr constr => "C" + constr.Tag + "/" + constr.Fields.Length,
        VmList list => "L/" + list.Values.Length,
        VmMap map => "M/" + map.Entries.Length,
        VmInt => "I",
        VmBytes bytes => "B/" + bytes.Value.Length,
        _ => throw new ArgumentOutOfRangeException(nameof(data))
    };

    private static IComparer<ReadOnlyMemory<byte>> Instance(string name) =>
        (IComparer<ReadOnlyMemory<byte>>)typeof(ScriptContextBuilder).Assembly.GetType("Chrysalis.Tx.Extensions." + name)!.GetField("Instance")!.GetValue(null)!;
}
