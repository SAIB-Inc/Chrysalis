using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Blake2Fast;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Codec.Test;

// Typed hash and id values (X18): the red-first facts (R1-R3), the parity facts (P1-P3), the wrong-length facts (N10) and the value facts (N11).
public class TypedIdTests
{
    public static TheoryData<string, int, int> WrongLengthRows => new()
    {
        { "DatumHashOption.DatumHash", 31, 32 },
        { "DatumHashOption.DatumHash", 33, 32 },
        { "Credential.Hash", 27, 28 },
        { "Credential.Hash", 29, 28 },
        { "AlonzoHeaderBody.PrevHash", 31, 32 },
        { "ConwayTransactionBody.ScriptDataHash", 33, 32 },
        { "Anchor.ContentHash", 31, 32 },
        { "ScriptPubKey.KeyHash", 29, 28 },
        { "StakeDelegation.PoolKeyHash", 56, 28 },
        { "ByronBlockHead.PrevBlock", 31, 32 }
    };

    // R1: the generated getter refuses a member of another length when it is read (D2 (a)).
    [Theory]
    [MemberData(nameof(WrongLengthRows))]
    public void WrongLengthMemberIsRefused(string member, int length, int size)
    {
        ArgumentNullException.ThrowIfNull(member);
        byte[] wire = Members[member].Wire(Fill(length, 1));
        CborValidationException error = Assert.Throws<CborValidationException>(() => _ = Members[member].Read(wire));
        Assert.Contains(member[(member.IndexOf('.', StringComparison.Ordinal) + 1)..], error.TypePath, StringComparison.Ordinal);
        Assert.Contains(size.ToString(CultureInfo.InvariantCulture), error.Expected, StringComparison.Ordinal);
    }

    // R2: a map key is read when the map is read.
    [Fact]
    public void WrongLengthPolicyKeyIsRefused()
    {
        byte[] wire = [0xA1, .. Bstr(Fill(27, 1)), 0xA1, 0x41, 0x61, 0x01];
        CborValidationException error = Assert.Throws<CborValidationException>(() => _ = MultiAssetOutput.Read(wire).Value);
        Assert.Contains("28", error.Expected, StringComparison.Ordinal);
    }

    // R3: a list item is read at the enumeration step.
    [Fact]
    public void WrongLengthListItemIsRefused()
    {
        byte[] wire = [0xA4, 0x00, 0x80, 0x01, 0x80, 0x02, 0x00, 0x0E, 0x81, .. Bstr(Fill(27, 1))];
        ConwayTransactionBody body = ConwayTransactionBody.Read(wire);
        CborValidationException error = Assert.Throws<CborValidationException>(() => _ = body.RequiredSigners!.Value.Cast<object>().ToArray());
        Assert.Contains("28", error.Expected, StringComparison.Ordinal);
    }

    // P1: the bytes of the id member of records no corpus fixture holds.
    [Fact]
    public void ParityMemberBytes()
    {
        byte[] id28 = Fill(28, 1);
        byte[] id28b = Fill(28, 40);
        byte[] id32 = Fill(32, 80);
        byte[] id32b = Fill(32, 120);
        byte[] genesis = [0x84, 0x05, .. Bstr(id28), .. Bstr(id28b), .. Bstr(id32)];
        byte[] nonce = [0x82, 0x01, .. Bstr(id32)];
        byte[] updates = [0xA1, .. Bstr(id28), 0xA0];
        byte[] constitution = [0x82, 0x82, 0x61, 0x75, .. Bstr(id32), .. Bstr(id28)];
        byte[] parameterChange = [0x84, 0x00, 0xF6, 0xA0, .. Bstr(id28)];
        byte[] treasury = [0x83, 0x02, 0xA0, .. Bstr(id28)];
        byte[] ebb = [0x85, 0x00, .. Bstr(id32), .. Bstr(id32b), 0x00, 0x00];
        Assert.Multiple(
            () => Assert.Equal(id28, GenesisKeyDelegation.Read(genesis).GenesisHash.ToArray()),
            () => Assert.Equal(id28b, GenesisKeyDelegation.Read(genesis).GenesisDelegateHash.ToArray()),
            () => Assert.Equal(id32, GenesisKeyDelegation.Read(genesis).VrfKeyHash.ToArray()),
            () => Assert.Equal(id32, NonceWithHash.Read(nonce).Hash.ToArray()),
            () => Assert.Equal(id28, ProposedProtocolParameterUpdates.Read(updates).Value.Keys.Single().ToArray()),
            () => Assert.Equal(id28, Constitution.Read(constitution).GuardrailsScriptHash!.Value.ToArray()),
            () => Assert.Equal(id28, ParameterChangeAction.Read(parameterChange).PolicyHash!.Value.ToArray()),
            () => Assert.Equal(id28, TreasuryWithdrawalsAction.Read(treasury).PolicyHash!.Value.ToArray()),
            () => Assert.Equal(id32, ByronEbbHead.Read(ebb).PrevBlock.ToArray()),
            () => Assert.Equal(id32b, ByronEbbHead.Read(ebb).BodyProof.ToArray()));
    }

    // P2: a chunked id reads as its bytes; an F6 or absent nullable member reads as null.
    [Fact]
    public void ParityChunkedAndNullForms()
    {
        byte[] chunked = [0x82, 0x5F, 0x50, .. Fill(16, 1), 0x50, .. Fill(16, 17), 0xFF, 0x00];
        byte[] header = [0x8F, 0x00, 0x00, 0xF6, .. Bstr(Fill(32, 1)), .. Bstr(Fill(32, 1)), 0x82, 0x40, 0x40, 0x82, 0x40, 0x40, 0x00, .. Bstr(Fill(32, 1)), .. Bstr(Fill(32, 1)), 0x00, 0x00, .. Bstr(Fill(64, 1)), 0x00, 0x00];
        byte[] body = [0xA3, 0x00, 0x80, 0x01, 0x80, 0x02, 0x00];
        byte[] output = [0x82, .. Bstr(Fill(29, 1)), 0x00];
        Assert.Multiple(
            () => Assert.Equal(Fill(32, 1), TransactionInput.Read(chunked).TransactionId.ToArray()),
            () => Assert.Null(AlonzoHeaderBody.Read(header).PrevHash),
            () => Assert.Null(ConwayTransactionBody.Read(body).ScriptDataHash),
            () => Assert.Null(AlonzoTransactionOutput.Read(output).DatumHash));
    }

    // P3: Create then Serialize through a test-local wrapper that converts to whatever the parameter is.
    [Fact]
    public void ParityFreshWrite()
    {
        IdBytes tx = new(Fill(32, 1));
        IdBytes hash28 = new(Fill(28, 2));
        IdBytes datum = new(Fill(32, 3));
        IdBytes policy = new(Fill(28, 4));
        Assert.Multiple(
            () => Assert.Equal("825820" + Convert.ToHexString(tx.Value) + "07", Convert.ToHexString(CborSerializer.Serialize(TransactionInput.Create(tx, 7)))),
            () => Assert.Equal("8200581C" + Convert.ToHexString(hash28.Value), Convert.ToHexString(CborSerializer.Serialize(Credential.Create(0, hash28)))),
            () => Assert.Equal("82005820" + Convert.ToHexString(datum.Value), Convert.ToHexString(CborSerializer.Serialize(DatumHashOption.Create(datum)))),
            () => Assert.Equal("A1581C" + Convert.ToHexString(policy.Value) + "A1416101",
                Convert.ToHexString(CborSerializer.Serialize(MultiAssetOutput.Create([new(policy, TokenBundleOutput.Create([new(Convert.FromHexString("61"), 1UL)]))])))));
    }

    private static readonly string[] Modes = ["m1", "m2", "m3"];

    private static readonly (string Name, int Size, Func<byte[], object> New, Func<string, object> Parse, Func<string, bool> TryParse)[] IdTypes =
    [
        ("TxId", TxId.Size, bytes => new TxId(bytes), text => TxId.Parse(text), text => TxId.TryParse(text, out _)),
        ("BlockHash", BlockHash.Size, bytes => new BlockHash(bytes), text => BlockHash.Parse(text), text => BlockHash.TryParse(text, out _)),
        ("DatumHash", DatumHash.Size, bytes => new DatumHash(bytes), text => DatumHash.Parse(text), text => DatumHash.TryParse(text, out _)),
        ("Hash32", Hash32.Size, bytes => new Hash32(bytes), text => Hash32.Parse(text), text => Hash32.TryParse(text, out _)),
        ("PolicyId", PolicyId.Size, bytes => new PolicyId(bytes), text => PolicyId.Parse(text), text => PolicyId.TryParse(text, out _)),
        ("ScriptHash", ScriptHash.Size, bytes => new ScriptHash(bytes), text => ScriptHash.Parse(text), text => ScriptHash.TryParse(text, out _)),
        ("KeyHash", KeyHash.Size, bytes => new KeyHash(bytes), text => KeyHash.Parse(text), text => KeyHash.TryParse(text, out _)),
        ("PoolId", PoolId.Size, bytes => new PoolId(bytes), text => PoolId.Parse(text), text => PoolId.TryParse(text, out _)),
        ("Hash28", Hash28.Size, bytes => new Hash28(bytes), text => Hash28.Parse(text), text => Hash28.TryParse(text, out _))
    ];

    public static TheoryData<string> IdTypeNames => [.. IdTypes.Select(type => type.Name)];

    // N10: another length is a typed error on every way in: the constructor, Parse, TryParse, and the decode path (D3).
    [Theory]
    [MemberData(nameof(IdTypeNames))]
    public void WrongLengthIsATypedError(string name)
    {
        (_, int size, Func<byte[], object> create, Func<string, object> parse, Func<string, bool> tryParse) = IdTypes.Single(type => type.Name == name);
        string valid = new('a', size * 2);
        Assert.Multiple(
            () => Assert.All([size - 1, size + 1, 0, size + 4], length => Assert.Throws<ArgumentException>(() => create(new byte[length]))),
            () => Assert.All([(size * 2) - 1, (size * 2) + 1, (size * 2) + 2, 0, size], digits => Assert.Throws<FormatException>(() => parse(new string('a', digits)))),
            () => Assert.Throws<FormatException>(() => parse(valid[..^1] + "g")),
            () => Assert.False(tryParse(valid[..^1] + "g")),
            () => Assert.False(tryParse(valid[..^2])));
    }

    // N10, decode path: Offset is relative to the owning value, TypePath names the member, Expected the size, Actual the length.
    [Fact]
    public void WrongLengthOnTheDecodePathNamesTheMember()
    {
        byte[] wire = [0x82, 0x00, .. Bstr(Fill(27, 1))];
        CborValidationException error = Assert.Throws<CborValidationException>(() => _ = Credential.Read(wire).Hash);
        Assert.Multiple(
            () => Assert.Equal(2, error.Offset),
            () => Assert.StartsWith("Chrysalis.Codec.Types.Cardano.Core.Transaction.Credential.Hash", error.TypePath, StringComparison.Ordinal),
            () => Assert.Equal("28-byte Hash28", error.Expected),
            () => Assert.Equal("27", error.Actual));
    }

    // N11: an id is a dictionary key and a set member with no allocation, equal across buffers, default is the zero value, and the value is exactly its bytes.
    [Fact]
    public void IdAsDictionaryKeyAllocatesNothing()
    {
        byte[] first = Fill(32, 1);
        byte[] second = Fill(32, 1);
        Dictionary<TxId, int> dictionary = new() { [new TxId(first)] = 7 };
        HashSet<PolicyId> set = [new PolicyId(Fill(28, 3))];
        TxId probe = new(second);
        PolicyId policy = new(Fill(28, 3));
        int hits = 0;
        for (int i = 0; i < 10; i++)
        {
            hits += dictionary.TryGetValue(probe, out int warm) && set.Contains(policy) ? warm : 0;
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            hits += dictionary.TryGetValue(probe, out int value) && set.Contains(policy) ? value : 0;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        PolicyId zero = default;
        Assert.Multiple(
            () => Assert.Equal(0, allocated),
            () => Assert.Equal(7070, hits),
            () => Assert.Equal(new TxId(first), probe),
            () => Assert.Equal(new byte[32], default(TxId).ToArray()),
            () => Assert.True(zero == new PolicyId(new byte[28])),
            () => Assert.False(new TxId(first).Equals(new TxId([.. first[..8], .. Fill(24, 100)]))),
            () => Assert.Equal(IdTypes.Select(type => type.Size).ToArray(), new[] { Unsafe.SizeOf<TxId>(), Unsafe.SizeOf<BlockHash>(), Unsafe.SizeOf<DatumHash>(), Unsafe.SizeOf<Hash32>(), Unsafe.SizeOf<PolicyId>(), Unsafe.SizeOf<ScriptHash>(), Unsafe.SizeOf<KeyHash>(), Unsafe.SizeOf<PoolId>(), Unsafe.SizeOf<Hash28>() }));
    }

    // K3's second fact: two ids that agree on their first bytes and differ later are different values.
    [Fact]
    public void IdsThatShareAPrefixAreDifferentValues()
    {
        byte[] left = Fill(32, 1);
        byte[] right = [.. left];
        right[^1] ^= 0xFF;
        TxId a = new(left), b = new(right);
        HashSet<TxId> set = [a];
        Assert.Multiple(
            () => Assert.NotEqual(a, b),
            () => Assert.True(a != b),
            () => Assert.DoesNotContain(b, set),
            () => Assert.NotEqual(0, a.CompareTo(b)));
    }

    // N1-N9: one theory over TestData/X18Ids/vectors.tsv. A row: id type, mode, the outside text, the project that owns the source, the source, the locator.
    //   m1: the id is read from the bytes: the locator is "<root>:<member path>" (a root type, then public members; "[*]" visits every item; a union is read through its case).
    //   m2: the id is the content of the source (a file of raw id bytes): the locator is empty.
    //   m3: the id is the hash of named bytes: "<blake2b224|blake2b256>[+<prefix hex>]:<root>:<path>", the path ending in a byte string ("Raw" as a root takes the whole source).
    public static TheoryData<string, string, string, string, string> VectorRows
    {
        get
        {
            TheoryData<string, string, string, string, string> rows = [];
            foreach (string[] cells in VectorFile())
            {
                rows.Add(cells[0], cells[1], cells[2], cells[4], cells[5]);
            }

            return rows;
        }
    }

    [Theory]
    [MemberData(nameof(VectorRows))]
    public void IdFormatsAndParses(string type, string mode, string text, string source, string locator)
    {
        (_, int size, Func<byte[], object> create, Func<string, object> parse, Func<string, bool> tryParse) = IdTypes.Single(row => row.Name == type);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(locator);
        byte[] sourceBytes = SourceBytes(source);
        object value = mode switch
        {
            "m1" => AtPath(sourceBytes, locator, text),
            "m2" => create(sourceBytes),
            "m3" => create(HashOf(sourceBytes, locator, size)),
            _ => throw new InvalidOperationException($"Unknown mode {mode}.")
        };
        Assert.Equal(type, value.GetType().Name);
        Assert.Multiple(
            () => Assert.Equal(text, value.ToString()),
            () => Assert.Equal(value, parse(text)),
            () => Assert.True(tryParse(text)),
            () => Assert.Equal(value, parse(text.ToUpperInvariant())),
            () => Assert.True(tryParse(text.ToUpperInvariant())));
    }

    // Every id type has a row, every row names a mode and a project, and the file has at least fourteen rows.
    [Fact]
    public void EveryIdTypeHasAVectorRow()
    {
        List<string[]> rows = VectorFile();
        Assert.Multiple(
            () => Assert.Equal(IdTypes.Select(row => row.Name).Order(StringComparer.Ordinal), rows.Select(cells => cells[0]).Distinct().Order(StringComparer.Ordinal)),
            () => Assert.All(rows, cells => Assert.Contains(cells[1], Modes)),
            () => Assert.All(rows, cells => Assert.StartsWith("Chrysalis.", cells[3], StringComparison.Ordinal)),
            () => Assert.True(rows.Count >= 14, $"{rows.Count} rows"));
    }

    private static List<string[]> VectorFile() =>
    [
        .. File.ReadAllLines(Path.Combine(FreshReencodeTests.RepositoryRoot(), "src", "Chrysalis.Codec.Test", "TestData", "X18Ids", "vectors.tsv"))
            .Where(line => line.Length > 0 && line[0] != '#')
            .Select(line => line.Split('\t'))
    ];

    private static byte[] SourceBytes(string source)
    {
        int hash = source.IndexOf('#', StringComparison.Ordinal);
        string path = Path.Combine(FreshReencodeTests.RepositoryRoot(), (hash < 0 ? source : source[..hash]).Replace('/', Path.DirectorySeparatorChar));
        if (hash < 0)
        {
            return File.ReadAllBytes(path);
        }

        // "<file>#<row id>": the cborHex of that row of a JSON file of rows.
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        string id = source[(hash + 1)..];
        JsonElement row = document.RootElement.GetProperty("rows").EnumerateArray().Single(candidate => candidate.GetProperty("id").GetString() == id);
        return Convert.FromHexString(row.GetProperty("cborHex").GetString()!);
    }

    private static object Decode(string root, byte[] bytes) => root switch
    {
        "PostMaryTransaction" => CborSerializer.Deserialize<PostMaryTransaction>(bytes),
        "BlockWithEra" => CborSerializer.Deserialize<BlockWithEra>(bytes),
        _ => throw new InvalidOperationException($"Unknown root {root}.")
    };

    private static object AtPath(byte[] bytes, string locator, string text)
    {
        string[] parts = locator.Split(':', 2);
        foreach (object candidate in Walk(Decode(parts[0], bytes), parts[1]))
        {
            if (candidate.GetType().GetMethod("ToArray", Type.EmptyTypes)?.Invoke(candidate, null) is byte[] found
                && string.Equals(Convert.ToHexString(found), text, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"No value at {locator} has the bytes of {text}.");
    }

    private static byte[] HashOf(byte[] bytes, string locator, int size)
    {
        string[] parts = locator.Split(':', 3);
        string[] algorithm = parts[0].Split('+');
        Assert.Equal(size, algorithm[0] switch { "blake2b224" => 28, "blake2b256" => 32, _ => throw new InvalidOperationException($"Unknown hash {algorithm[0]}.") });
        byte[] item = parts[1] == "Raw" ? bytes : ((ReadOnlyMemory<byte>)Walk(Decode(parts[1], bytes), parts[2]).First()).ToArray();
        return Blake2b.HashData(size, [.. algorithm.Length > 1 ? Convert.FromHexString(algorithm[1]) : [], .. item]);
    }

    private static List<object> Walk(object root, string path)
    {
        List<object> current = [root];
        foreach (string segment in path.Split('.'))
        {
            bool each = segment.EndsWith("[*]", StringComparison.Ordinal);
            string name = each ? segment[..^3] : segment;
            List<object> next = [];
            foreach (object item in current)
            {
                object unwrapped = item is IUnion union ? union.Value! : item;
                PropertyInfo? property = unwrapped.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                if (property is null || property.GetIndexParameters().Length != 0 || property.GetValue(unwrapped) is not { } member)
                {
                    continue;
                }

                if (!each)
                {
                    next.Add(member);
                    continue;
                }

                foreach (object element in (IEnumerable)(member is IUnion list ? list.Value! : member))
                {
                    next.Add(element);
                }
            }

            current = next;
        }

        return current;
    }

    private static readonly Dictionary<string, (Func<byte[], byte[]> Wire, Func<byte[], object?> Read)> Members = new()
    {
        ["DatumHashOption.DatumHash"] = (id => [0x82, 0x00, .. Bstr(id)], wire => DatumHashOption.Read(wire).DatumHash),
        ["Credential.Hash"] = (id => [0x82, 0x00, .. Bstr(id)], wire => Credential.Read(wire).Hash),
        ["AlonzoHeaderBody.PrevHash"] = (id => [0x8F, 0x00, 0x00, .. Bstr(id), .. Bstr(Fill(32, 1)), .. Bstr(Fill(32, 1)), 0x82, 0x40, 0x40, 0x82, 0x40, 0x40, 0x00, .. Bstr(Fill(32, 1)), .. Bstr(Fill(32, 1)), 0x00, 0x00, .. Bstr(Fill(64, 1)), 0x00, 0x00], wire => AlonzoHeaderBody.Read(wire).PrevHash),
        ["ConwayTransactionBody.ScriptDataHash"] = (id => [0xA4, 0x00, 0x80, 0x01, 0x80, 0x02, 0x00, 0x0B, .. Bstr(id)], wire => ConwayTransactionBody.Read(wire).ScriptDataHash),
        ["Anchor.ContentHash"] = (id => [0x82, 0x61, 0x75, .. Bstr(id)], wire => Anchor.Read(wire).ContentHash),
        ["ScriptPubKey.KeyHash"] = (id => [0x82, 0x00, .. Bstr(id)], wire => ScriptPubKey.Read(wire).KeyHash),
        ["StakeDelegation.PoolKeyHash"] = (id => [0x83, 0x02, 0x82, 0x00, .. Bstr(Fill(28, 1)), .. Bstr(id)], wire => StakeDelegation.Read(wire).PoolKeyHash),
        ["ByronBlockHead.PrevBlock"] = (id => [0x85, 0x00, .. Bstr(id), 0x00, 0x00, 0x00], wire => ByronBlockHead.Read(wire).PrevBlock)
    };

    private static byte[] Fill(int length, byte seed) => [.. Enumerable.Range(seed, length).Select(i => (byte)i)];

    private static byte[] Bstr(byte[] data) => data.Length < 24 ? [(byte)(0x40 + data.Length), .. data] : [0x58, (byte)data.Length, .. data];

    // P3 helper: converts to whatever the parameter is (D11 binds the library, not a test helper). Stage 2 replaced its ReadOnlyMemory conversion by the four id types.
    private readonly record struct IdBytes(byte[] Value)
    {
        public static implicit operator TxId(IdBytes id) => new(id.Value);

        public static implicit operator Hash28(IdBytes id) => new(id.Value);

        public static implicit operator DatumHash(IdBytes id) => new(id.Value);

        public static implicit operator PolicyId(IdBytes id) => new(id.Value);
    }
}
