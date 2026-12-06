using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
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
using VmWriter = Chrysalis.Plutus.Cbor.CborWriter;

namespace Chrysalis.Tx.Test;

/// <summary>Compares the Conway translation goldens with the three VM transaction views.</summary>
public sealed class TranslationGoldenTests
{
    // The generator passed 1684445839000 as seconds. Compare relative to that origin.
    private const long GoldenStartMs = 1_684_445_839_000_000;
    private static readonly SlotNetworkConfig Slots = new(DateTimeOffset.UnixEpoch, [new SlotEra(0, 1_000)]);
    private static readonly Lazy<(JsonElement Pin, List<Case> Cases)> Corpus = new(Load);
    private static readonly string[][] Fields =
    [
        "inputs outputs fee mint dcert wdrl validRange signatories data id".Split(' '),
        "inputs referenceInputs outputs fee mint dcert wdrl validRange signatories redeemers data id".Split(' '),
        "inputs referenceInputs outputs fee mint txCerts wdrl validRange signatories redeemers data id votes proposalProcedures currentTreasuryAmount treasuryDonation".Split(' ')
    ];

    // Each entry names one item's exact keys from the pinned ledger side; remove it when the item is fixed.
    private static readonly (string Field, string Item, int[] Cases, int Nodes, string Keys, Func<VmData, IEnumerable<string>> Where)[] Known =
    [
        ("txCerts", "T6 M-f 1: no registration or deregistration deposit from protocol version 10",
            [18, 34, 37, 39, 42, 46, 48, 49, 63, 71, 78, 86, 89, 91, 92], 42, "00f754bd1306734bf4b7b6bf3b9b3e3154b305a184cf767a5ed5f4716f1a6529",
            certs => from c in Items(certs) where Tag(c.Node) <= 1 && Tag(Field(c.Node, 1)) == 0 select $"{c.Path}.1"),
        ("proposalProcedures", "T6 M-f 3 (T7): a proposal return credential has one constructor too many",
            [13, 18, 28, 34, 37, 39, 42, 43, 46, 48, 49, 51, 62, 63, 71, 77, 78, 84, 87, 89, 90, 91, 92, 94, 98], 463, "62300db7d9e2e660c28f076895f9c6233012b7a33b3ac07b32ed7c10375193e0",
            proposals => from p in Items(proposals) select $"{p.Path}.1{Wrapped(Field(p.Node, 1))}"),
        ("proposalProcedures", "T6 M-f 3 (T7): a treasury withdrawal key has one constructor too many",
            [28, 34, 37, 39, 42, 46, 48, 49, 51, 63, 71, 77, 78, 84, 87, 89, 90, 91, 94, 98], 856, "bd3c0d12de9fd52a92634fda4ef26415396167da0d4df4fb40f56f01279e2451",
            proposals => Items(proposals).Where(p => Tag(Field(p.Node, 2)) == 2).SelectMany(p =>
                ((VmMap)Field(Field(p.Node, 2), 0)).Entries.Select((e, i) => $"{p.Path}.2.0{{{i}}}.key{Wrapped(e.Key)}"))),
        ("proposalProcedures", "T6 M-f 12 (T7): changed parameters are replaced by an empty map",
            [13, 28, 34, 37, 39, 42, 43, 46, 49, 51, 63, 71, 77, 78, 84, 87, 89, 90, 91, 92, 94, 98], 72, "f4cffd962641fb5150a03744238e4393c05d81ef5676923a43b1f2d828ecdb64",
            proposals => from p in Items(proposals) let action = Field(p.Node, 2)
                         where Tag(action) == 0 && Field(action, 1) is VmMap { Entries.IsEmpty: false } select $"{p.Path}.2.1"),
        ("proposalProcedures", "T6 M-f 13 (T7): a hard-fork version is a list instead of a constructor",
            [13, 18, 28, 34, 37, 39, 42, 43, 46, 48, 49, 51, 63, 77, 84, 87, 89, 90, 91, 92, 94, 98], 64, "37884d62121ebb5eb16f4513986ed17ea81b066975610e1b765f69f041790105",
            proposals => from p in Items(proposals) where Tag(Field(p.Node, 2)) == 1 select $"{p.Path}.2.1"),
        ("proposalProcedures", "T6 M-f 14 (T7): committee update members and threshold are placeholders",
            [13, 28, 34, 37, 39, 42, 43, 46, 48, 49, 62, 63, 71, 77, 78, 84, 87, 89, 90, 91, 92, 94, 98], 207, "9ccd6612c8797c196d65ca919c486cb54db53cfa3389f1f92954ea3928b372a3",
            proposals => Items(proposals).Where(p => Tag(Field(p.Node, 2)) == 4).SelectMany(p => CommitteeNodes(Field(p.Node, 2), p.Path)))
    ];
    private static IEnumerable<(VmData Node, string Path)> Items(VmData node) => ((VmList)node).Values.Select((item, i) => (item, $"[{i}]"));
    private static VmData Field(VmData node, int index) => ((VmConstr)node).Fields[index];
    private static int Tag(VmData node) => (int)((VmConstr)node).Tag;
    private static string Wrapped(VmData credential) => Tag(credential) == 0 ? ".0" : "";
    private static IEnumerable<string> CommitteeNodes(VmData action, string path)
    {
        if (Field(action, 1) is VmList { Values.IsEmpty: false }) { yield return $"{path}.2.1"; }
        if (Field(action, 2) is VmMap { Entries.IsEmpty: false }) { yield return $"{path}.2.2"; }
        yield return $"{path}.2.3";
    }

    [Fact]
    public void TheGoldenFileIsThePinnedSet()
    {
        (JsonElement pin, List<Case> cases) = Corpus.Value;
        Assert.Equal(pin.GetProperty("cases").GetInt32(), cases.Count);
        for (int wire = 0; wire < Fields.Length; wire++)
        { Assert.Equal(pin.GetProperty($"v{wire + 1}").GetInt32(), cases.Count(c => c.WireLanguage == wire)); }
        Assert.All(cases, c => Assert.InRange(c.Major, 9, 11));
    }

    [Fact]
    public void EveryViewEqualsTheLedgersExceptTheListedNodes()
    {
        List<Case> cases = Corpus.Value.Cases;
        Dictionary<Key, string> listed = [];
        foreach ((string field, string item, int[] indices, int nodes, string hash, Func<VmData, IEnumerable<string>> paths) in Known)
        {
            List<Key> keys = [.. indices.SelectMany(index =>
                paths(cases[index].Expected.Fields[Array.IndexOf(Fields[cases[index].WireLanguage], field)])
                    .Select(path => new Key(index, field, path)))];
            string digest = Sha256(Encoding.UTF8.GetBytes(string.Concat(keys.Select(k => $"{k}\n").Order(StringComparer.Ordinal))));
            Assert.True(keys.Count == nodes && digest == hash,
                $"{item}: expected {nodes} keys, SHA-256 {hash}; found {keys.Count}, SHA-256 {digest}");
            foreach (Key key in keys) { Assert.True(listed.TryAdd(key, item), $"Two entries name {key}"); }
        }

        Dictionary<Key, string> differences = [];
        foreach (Case c in cases)
        {
            VmData? actual = null;
            Exception? error = Record.Exception(() => { actual = Build(c); });
            if (error is not null)
            {
                differences.Add(new(c.Index, "(throws)", "."), $"{error.GetType().Name}: {error.Message}");
            }
            else if (actual is not VmConstr info || info.Tag != c.Expected.Tag || info.Fields.Length != c.Expected.Fields.Length)
            {
                differences.Add(new(c.Index, "(shape)", "."), $"expected {Head(c.Expected)}, actual {(actual is null ? "null" : Head(actual))}");
            }
            else
            {
                for (int i = 0; i < info.Fields.Length; i++)
                {
                    Key key = new(c.Index, Fields[c.WireLanguage][i], ".");
                    Compare(c.Expected.Fields[i], info.Fields[i], "", "-", (path, detail) => differences.Add(key with { Path = path }, detail));
                }
            }
        }

        KeyValuePair<Key, string>[] unlisted = [.. differences.Where(pair => !listed.ContainsKey(pair.Key))];
        IEnumerable<IGrouping<string, KeyValuePair<Key, string>>> groups = unlisted.GroupBy(p => $"{p.Key.Field} {Regex.Replace(p.Key.Path, "[0-9]+(?=[\\]\\}])", "*")}");
        List<string> messages = [.. groups.Select(g => $"unlisted group: {g.Key}: {g.Count()} nodes in cases {string.Join(" ", g.Select(p => p.Key.Case).Distinct())}")];
        messages.AddRange(unlisted.Select(p => $"unlisted: case {p.Key.Case} V{cases[p.Key.Case].Version} pv{cases[p.Key.Case].Major} {p.Key.Field} {p.Key.Path} {p.Value}"));
        messages.AddRange(listed.Where(p => !differences.ContainsKey(p.Key))
            .Select(p => $"listed but equal: case {p.Key} ({p.Value}): its entry no longer finds a difference here"));
        Assert.True(messages.Count == 0, string.Join('\n', messages));
    }
    private static VmData Build(Case c)
    {
        PostMaryTransaction tx = (PostMaryTransaction)ITransaction.Read(c.Tx, Era.Conway, out int consumed);
        Assert.Equal(c.Tx.Length, consumed);
        ConwayTransactionBody body = (ConwayTransactionBody)tx.Body;
        PostAlonzoTransactionWitnessSet witnesses = (PostAlonzoTransactionWitnessSet)tx.Witnesses;
        List<ResolvedInput> utxos = [.. c.Utxos.Select(p => CborSerializer.Deserialize<ResolvedInput>((byte[])[0x82, .. p.Key.Span, .. p.Value.Span]))];
        if (c.Version == 3) { return ScriptContextBuilder.BuildTxInfoV3(body, witnesses, utxos, Slots); }
        return ScriptContextBuilder.BuildLegacyTxInfo(c.Version, body, witnesses, utxos, Slots,
            [.. body.Inputs.OrderBy(i => i.TransactionId, ByteMemoryComparer.Instance).ThenBy(i => i.Index).Select(i => (i,
                utxos.Single(u => u.Outref.Index == i.Index && u.Outref.TransactionId.Span.SequenceEqual(i.TransactionId.Span)).Output))],
            body.Mint is { } m ? [.. m.Value.OrderBy(p => p.Key, ByteMemoryComparer.Instance).Select(p => (p.Key, p.Value))] : null,
            body.Certificates is { } certs ? [.. certs] : [],
            body.Withdrawals is { } w ? [.. w.Value.OrderBy(p => p.Key.Value, RewardAccountComparer.Instance).Select(p => (p.Key, p.Value))] : [],
            ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers));
    }
    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private sealed record Case(int Index, int Major, int WireLanguage,
        List<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> Utxos, ReadOnlyMemory<byte> Tx, VmConstr Expected)
    {
        public int Version => WireLanguage + 1;
    }
    private readonly record struct Key(int Case, string Field, string Path)
    {
        public override string ToString() => $"{Case} {Field} {Path}";
    }

    private static (JsonElement, List<Case>) Load()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Chrysalis.slnx"))) { root = root.Parent; }
        Assert.NotNull(root);
        string plutus = Path.Combine(root.FullName, "src", "Chrysalis.Plutus.Test");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(plutus, "conformance-translations.json")));
        JsonElement pin = doc.RootElement;
        JsonElement tree = pin.GetProperty("tree");
        string path = Path.Combine(plutus, "plutus-conformance", tree.GetProperty("id").GetString()!,
            tree.GetProperty("path").GetString()!, pin.GetProperty("golden").GetString()!);
        if (!File.Exists(path)) { Assert.Fail($"Missing {path}; run src/Chrysalis.Plutus.Test/fetch_conformance.py"); }
        byte[] bytes = File.ReadAllBytes(path);
        Assert.Equal(pin.GetProperty("goldenSha256").GetString(), Sha256(bytes));
        return (pin.Clone(), new GoldenReader(bytes).ReadCases());
    }

    // Codec.Serialise stores type-directed arrays, not the VM's Data encoding.
    private enum Kind { Record, Newtype, List, Map, Pairs, Optional, Bool, Int, Bytes, Data, Time }
    private sealed record Shape(Kind Kind, params Shape[][] Fields);
    private static Shape Rec(params Shape[][] arms) => new(Kind.Record, arms);
    private static Shape New(Shape x) => new(Kind.Newtype, [x]);
    private static Shape ListOf(Shape x) => new(Kind.List, [x]);
    private static Shape MapOf(Shape k, Shape v) => new(Kind.Map, [k, v]);
    private static Shape PairsOf(Shape k, Shape v) => new(Kind.Pairs, [k, v]);
    private static Shape Maybe(Shape x) => new(Kind.Optional, [x]);
    private static readonly Shape[] Views = MakeViews();

    private static Shape[] MakeViews()
    {
        Shape integer = new(Kind.Int), bytes = new(Kind.Bytes), data = new(Kind.Data), time = new(Kind.Time);
        Shape hash = New(bytes), coin = New(integer), txId1 = Rec([bytes]), cred = Rec([hash], [hash]);
        Shape staking = Rec([cred], [integer, integer, integer]), address = Rec([cred, Maybe(staking)]);
        Shape value = New(MapOf(hash, MapOf(hash, integer)));
        Shape ref1 = Rec([txId1, integer]), ref3 = Rec([hash, integer]);
        Shape out1 = Rec([address, value, Maybe(hash)]), datum = Rec([], [hash], [data]);
        Shape out2 = Rec([address, value, datum, Maybe(hash)]);
        Shape in1 = Rec([ref1, out1]), in2 = Rec([ref1, out2]), in3 = Rec([ref3, out2]);
        Shape dcert = Rec([staking], [staking], [staking, hash], [hash, hash], [hash, integer], [], []);
        Shape bound = Rec([Rec([], [time], []), new(Kind.Bool)]), range = Rec([bound, bound]);
        Shape purpose2 = Rec([hash], [ref1], [staking], [dcert]);
        Shape v1 = Rec([ListOf(in1), ListOf(out1), value, value, ListOf(dcert), PairsOf(staking, integer), range, ListOf(hash), PairsOf(hash, data), txId1]);
        Shape v2 = Rec([ListOf(in2), ListOf(in2), ListOf(out2), value, value, ListOf(dcert), MapOf(staking, integer), range, ListOf(hash),
            MapOf(purpose2, data), MapOf(hash, data), txId1]);

        Shape role = New(cred), drep = Rec([role], [], []), deleg = Rec([hash], [drep], [hash, drep]);
        Shape cert3 = Rec([cred, Maybe(coin)], [cred, Maybe(coin)], [cred, deleg], [cred, deleg, coin], [role, coin], [role], [role, coin],
            [hash, hash], [hash, integer], [role, role], [role]);
        Shape voter = Rec([role], [role], [hash]), vote = Rec([], [], []);
        Shape actionId = Rec([hash, integer]), prev = Maybe(actionId), rational = Rec([integer, integer]);
        Shape action = Rec([prev, New(New(data)), Maybe(hash)], [prev, rational], [MapOf(cred, coin), Maybe(hash)], [prev],
            [prev, ListOf(role), MapOf(role, integer), rational], [prev, Rec([Maybe(hash)])], []);
        Shape proposal = Rec([coin, cred, action]);
        Shape purpose3 = Rec([hash], [ref3], [cred], [integer, cert3], [voter], [integer, proposal]);
        Shape v3 = Rec([ListOf(in3), ListOf(in3), ListOf(out2), coin, value, ListOf(cert3), MapOf(cred, coin), range, ListOf(hash),
            MapOf(purpose3, data), MapOf(hash, data), hash, MapOf(voter, MapOf(actionId, vote)), ListOf(proposal), Maybe(coin), Maybe(coin)]);
        return [v1, v2, v3];
    }

    private ref struct GoldenReader(ReadOnlyMemory<byte> bytes)
    {
        private readonly ReadOnlyMemory<byte> _bytes = bytes;
        private CborReader _reader = new(bytes.Span);
        private int _index;
        private readonly int Offset => _bytes.Length - _reader.Buffer.Length;
        private readonly bool AtBreak => !_reader.Buffer.IsEmpty && _reader.Buffer[0] == 0xFF;
        private ReadOnlyMemory<byte> Slice() => _bytes.Slice(Offset, _reader.ReadDataItem().Length);
        private readonly void Require(bool condition, string node, int offset)
        {
            if (!condition) { throw new InvalidDataException($"Case {_index}, byte {offset}: invalid {node}"); }
        }
        private void NoTag() => Require(!_reader.TryReadSemanticTag(out _), "unexpected semantic tag", Offset - 1);

        private int ArraySize() { NoTag(); _reader.ReadBeginArray(); return _reader.ReadSize(); }
        private int UInt() { NoTag(); return checked((int)_reader.ReadUInt64()); }

        public List<Case> ReadCases()
        {
            Require(ArraySize() == -1, "outer array", 0);
            List<Case> cases = [];
            for (; !AtBreak; _index++)
            {
                int start = Offset;
                Require(ArraySize() == 6, "case header", start);
                Require(ArraySize() == 2, "protocol version", Offset);
                int major = UInt();
                _ = Slice(); // minor
                int wire = UInt();
                Require((uint)wire < Views.Length, "wire language", start);
                NoTag();
                _reader.ReadBeginMap();
                int size = _reader.ReadSize();
                List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>)> utxos = [];
                for (int i = 0; size < 0 ? !AtBreak : i < size; i++) { utxos.Add((Slice(), Slice())); }
                if (size < 0) { _ = Slice(); }
                ReadOnlyMemory<byte> tx = Slice();
                _ = Slice(); // purpose
                start = Offset;
                Require(ArraySize() == 2 && UInt() == wire, "versioned TxInfo", start);
                cases.Add(new(_index, major, wire, utxos, tx, (VmConstr)Read(Views[wire])));
            }
            _ = Slice();
            Require(_reader.Buffer.IsEmpty, "trailing bytes", Offset);
            return cases;
        }

        private VmData Read(Shape shape)
        {
            int start = Offset;
            try
            {
                switch (shape.Kind)
                {
                    case Kind.Record:
                        int size = ArraySize(), tag = UInt();
                        Require((uint)tag < shape.Fields.Length && size == shape.Fields[tag].Length + 1, $"constructor {tag}/{size - 1}", start);
                        ImmutableArray<VmData>.Builder fields = ImmutableArray.CreateBuilder<VmData>(size - 1);
                        foreach (Shape field in shape.Fields[tag]) { fields.Add(Read(field)); }
                        return new VmConstr(tag, fields.MoveToImmutable());
                    case Kind.Newtype:
                    case Kind.Time:
                        Require(ArraySize() == 2 && UInt() == 0, shape.Kind.ToString(), start);
                        return shape.Kind == Kind.Time ? new VmInt(((VmInt)Read(new(Kind.Int))).Value - GoldenStartMs) : Read(shape.Fields[0][0]);
                    case Kind.Optional:
                        int count = ArraySize();
                        Require(count is 0 or 1, "Maybe", start);
                        return count == 0 ? new VmConstr(1, []) : new VmConstr(0, [Read(shape.Fields[0][0])]);
                    case Kind.Bool:
                        NoTag();
                        return new VmConstr(_reader.ReadBoolean() ? 1 : 0, []);
                    case Kind.List:
                    case Kind.Map:
                    case Kind.Pairs:
                        if (shape.Kind == Kind.Map) { Require(ArraySize() == 2 && UInt() == 0, "map wrapper", start); }
                        int length = ArraySize();
                        Require(length is -1 or 0, "list", start);
                        ImmutableArray<VmData>.Builder items = ImmutableArray.CreateBuilder<VmData>();
                        ImmutableArray<(VmData, VmData)>.Builder entries = ImmutableArray.CreateBuilder<(VmData, VmData)>();
                        while (length < 0 && !AtBreak)
                        {
                            if (shape.Kind == Kind.List) { items.Add(Read(shape.Fields[0][0])); continue; }
                            Require(ArraySize() == 2, "pair", Offset);
                            VmData key = Read(shape.Fields[0][0]), value = Read(shape.Fields[0][1]);
                            if (shape.Kind == Kind.Map) { entries.Add((key, value)); }
                            else { items.Add(new VmConstr(0, [key, value])); }
                        }
                        if (length < 0) { _ = Slice(); }
                        return shape.Kind == Kind.Map ? new VmMap(entries.ToImmutable()) : new VmList(items.ToImmutable());
                    case Kind.Int:
                    case Kind.Bytes:
                    case Kind.Data:
                        if (shape.Kind == Kind.Bytes)
                        {
                            CborReader header = _reader;
                            Require(!header.TryReadSemanticTag(out _) && header.GetCurrentDataItemType() == CborDataItemType.ByteString
                                && header.ReadSize() >= 0, "definite byte string", start);
                        }
                        VmData data = VmReader.DecodePlutusData(Slice());
                        Require((shape.Kind != Kind.Int || data is VmInt) && (shape.Kind != Kind.Bytes || data is VmBytes), shape.Kind.ToString(), start);
                        return data;
                    default: throw new ArgumentOutOfRangeException(nameof(shape));
                }
            }
            catch (Exception error) when (error is not InvalidDataException)
            {
                throw new InvalidDataException($"Case {_index}, byte {start}: invalid {shape.Kind}", error);
            }
        }
    }
    private static void Compare(VmData expected, VmData actual, string path, string tags, Action<string, string> difference)
    {
        switch (expected, actual)
        {
            case (VmConstr e, VmConstr a) when e.Tag == a.Tag && e.Fields.Length == a.Fields.Length:
                string next = tags == "-" ? e.Tag.ToString(CultureInfo.InvariantCulture) : $"{tags}>{e.Tag}";
                for (int i = 0; i < e.Fields.Length; i++) { Compare(e.Fields[i], a.Fields[i], $"{path}.{i}", next, difference); }
                return;
            case (VmList e, VmList a) when e.Values.Length == a.Values.Length:
                for (int i = 0; i < e.Values.Length; i++) { Compare(e.Values[i], a.Values[i], $"{path}[{i}]", tags, difference); }
                return;
            case (VmMap e, VmMap a) when e.Entries.Length == a.Entries.Length:
                for (int i = 0; i < e.Entries.Length; i++)
                {
                    Compare(e.Entries[i].Key, a.Entries[i].Key, $"{path}{{{i}}}.key", tags, difference);
                    Compare(e.Entries[i].Value, a.Entries[i].Value, $"{path}{{{i}}}.value", tags, difference);
                }
                return;
            case (VmInt e, VmInt a) when e.Value == a.Value:
            case (VmBytes eb, VmBytes ab) when eb.Value.Span.SequenceEqual(ab.Value.Span):
                return;
            default:
                difference(path.Length == 0 ? "." : path, $"in {tags} {Head(expected)} vs {Head(actual)} expected {Hex(expected)} actual {Hex(actual)}");
                return;
        }
    }

    private static string Head(VmData data) => data switch
    {
        VmConstr c => $"C{c.Tag}/{c.Fields.Length}",
        VmList l => $"L/{l.Values.Length}",
        VmMap m => $"M/{m.Entries.Length}",
        VmInt => "I",
        VmBytes b => $"B/{b.Value.Length}",
        _ => throw new ArgumentOutOfRangeException(nameof(data))
    };

    private static string Hex(VmData data)
    {
        byte[] bytes = VmWriter.EncodePlutusData(data);
        return Convert.ToHexStringLower(bytes.AsSpan(0, Math.Min(32, bytes.Length)));
    }
}
