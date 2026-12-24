using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;

namespace Chrysalis.Codec.Test;

// Test-specific types for SundaeSwap datum testing

/// <summary>
/// Represents a single asset as a list [PolicyId, AssetName]
/// </summary>
[CborSerializable]
[CborList]
[CborIndefinite]
public partial record AssetClass(
    [CborOrder(0)] byte[] PolicyId,
    [CborOrder(1)] byte[] AssetName
) : ICborType
{
    public ReadOnlyMemory<byte> Raw { get; set; }
    public ulong ConstrIndex { get; set; }
    public bool IsIndefinite { get; set; }
}

/// <summary>
/// MultisigScript for SundaeSwap testing
/// </summary>
[CborSerializable]
[CborUnion]
public abstract partial record MultisigScript : ICborType
{
    public ReadOnlyMemory<byte> Raw { get; set; }
    public ulong ConstrIndex { get; set; }
    public bool IsIndefinite { get; set; }
}

[CborSerializable]
[CborConstr(0)]
[CborIndefinite]
public partial record Signature(
    [CborOrder(0)] byte[] KeyHash
) : MultisigScript;

[CborSerializable]
[CborConstr(1)]
public partial record AllOf(
    [CborOrder(0)] CborList<MultisigScript> Scripts
) : MultisigScript;

[CborSerializable]
[CborConstr(2)]
public partial record AnyOf(
    [CborOrder(0)] CborList<MultisigScript> Scripts
) : MultisigScript;

[CborSerializable]
[CborConstr(3)]
public partial record AtLeast(
    [CborOrder(0)] ulong Required,
    [CborOrder(1)] CborList<MultisigScript> Scripts
) : MultisigScript;

[CborSerializable]
[CborConstr(4)]
public partial record Before(
    [CborOrder(0)] long Time
) : MultisigScript;

[CborSerializable]
[CborConstr(5)]
public partial record After(
    [CborOrder(0)] long Time
) : MultisigScript;

[CborSerializable]
[CborConstr(6)]
public partial record Script(
    [CborOrder(0)] byte[] ScriptHash
) : MultisigScript;

/// <summary>
/// SundaeSwap V2 liquidity pool datum structure
/// Constructor 0 datum with 8 fields
/// </summary>
[CborSerializable]
[CborConstr(0)]
[CborIndefinite]
public partial record SundaeSwapPoolDatum(
    [CborOrder(0)]
    byte[] Identifier,  // Pool unique identifier (28 bytes)

    [CborOrder(1)]
    [CborIndefinite]
    List<AssetClass> Assets,  // Tuple of two assets [(PolicyId, AssetName), (PolicyId, AssetName)]

    [CborOrder(2)]
    ulong CirculatingLp,  // Total LP tokens in circulation

    [CborOrder(3)]
    ulong BidFeesPerTenThousand,  // Basis points for A->B swaps (60 = 0.6%)

    [CborOrder(4)]
    ulong AskFeesPerTenThousand,  // Basis points for B->A swaps (60 = 0.6%)

    [CborOrder(5)]
    [CborIndefinite]
    CborOption<MultisigScript> FeeManager,  // Optional fee manager script

    [CborOrder(6)]
    ulong MarketOpen,  // UNIX timestamp when trading is allowed (0 = open)
    [CborOrder(7)]
    ulong ProtocolFees  // ADA set aside for protocol fees
) : ICborType
{
    public ReadOnlyMemory<byte> Raw { get; set; }
    public ulong ConstrIndex { get; set; }
    public bool IsIndefinite { get; set; }
}

[PlutusData(0)]
public partial record ByteCollections(
    [CborOrder(0)] List<byte[]> Items,
    [CborOrder(1)] Dictionary<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>> Pairs
) : CborRecord;

[CborSerializable, CborConstr(6)] public readonly partial record struct Alt6 : ICborType;
[CborSerializable, CborConstr(7)] public readonly partial record struct Alt7 : ICborType;
[CborSerializable, CborConstr(127)] public readonly partial record struct Alt127 : ICborType;
[CborSerializable, CborConstr(128)] public readonly partial record struct Alt128 : ICborType;
[CborSerializable, CborConstr(1000)] public readonly partial record struct Alt1000 : ICborType;
[CborSerializable, CborConstr(128)] public partial record Alt128Class : CborRecord;

[CborSerializable, CborConstr]
public readonly partial record struct AnyAlt : ICborType
{
    [CborOrder(0)] public partial CborList<int> Fields { get; }
}

[CborSerializable, CborConstr] public partial record AnyAltClass([CborOrder(0)] CborList<int> Fields) : CborRecord;

public class PlutusConstrTests
{
    [Theory]
    [InlineData("SER-constr-tag6", "d87f80", 6)]
    [InlineData("SER-constr-tag7", "d9050080", 7)]
    [InlineData("SER-constr-tag127", "d9057880", 127)]
    [InlineData("SER-constr-tag128", "d86682188080", 128)]
    [InlineData("SER-constr-tag1000", "d866821903e880", 1000)]
    [InlineData("D-ser-constr-102-tag0", "d866820080", 0)]
    [InlineData("D-ser-constr-102-tag6", "d866820680", 6)]
    [InlineData("D-ser-constr-102-indef-outer", "d8669f0080ff", 0)]
    [InlineData("D-ser-constr-121-nonminimal-tag-head", "d9007980", 0)]
    public void GeneratedConstructorsUseTheNodeForm(string id, string input, int alternative)
    {
        byte[] wire = Convert.FromHexString(input);
        (string bytes, string flat) = PlutusBigIntTests.NodeRows.Value[id];
        Assert.Equal($"01000023766981{wire.Length:x2}{input}0001", flat);
        Assert.Equal(wire, PlutusData.Read(wire).Raw.ToArray());
        Assert.Equal(bytes, Convert.ToHexStringLower(PlutusConstr.Create((ulong)alternative, CborList.Create<PlutusData>([])).Raw.Span));
        switch (alternative)
        {
            case 6: Check(new Alt6(), Alt6.Read); break;
            case 7: Check(new Alt7(), Alt7.Read); break;
            case 127: Check(new Alt127(), Alt127.Read); break;
            case 128: Check(new Alt128(), Alt128.Read); Check(new Alt128Class(), Alt128Class.Read); break;
            case 1000: Check(new Alt1000(), Alt1000.Read); break;
            default: Check(new PlutusVoid(), PlutusVoid.Read); break;
        }
        void Check<T>(T value, Func<ReadOnlyMemory<byte>, T> read) where T : ICborType
        {
            Assert.Equal(bytes, Convert.ToHexStringLower(CborSerializer.Serialize(value)));
            Assert.Equal(wire, read(wire).Raw.ToArray());
        }
    }

    private static readonly string[] UnionCases = ["credential", "bool", "option", "script"];
    private static readonly bool[] EnvelopeForms = [false, true];

    public static IEnumerable<object[]> ConstructorUnionForms() =>
        from row in UnionCases
        from indefinite in EnvelopeForms
        select new object[] { row, indefinite };

    [Theory]
    [MemberData(nameof(ConstructorUnionForms))]
    public void ConstructorUnionsReadTag102(string row, bool indefinite)
    {
        (int alt, string fields, Func<ReadOnlyMemory<byte>, (ICborType Wire, object Case)> read) = Shape(row);
        byte[] wire = Convert.FromHexString($"D866{(indefinite ? "9F" : "82")}0{alt}{fields}{(indefinite ? "FF" : "")}");
        (ICborType _, object compact) = read(Convert.FromHexString($"D87{9 + alt:X}{fields}"));
        (ICborType extendedWire, object extended) = read(wire);
        Assert.Equal((compact.GetType(), Payload(compact)), (extended.GetType(), Payload(extended)));
        Assert.Equal(wire, extendedWire.Raw.ToArray());

        static (int Alt, string Fields, Func<ReadOnlyMemory<byte>, (ICborType Wire, object Case)> Read) Shape(string kind) => kind switch
        {
            "credential" => (0, "814101", data => { Types.Plutus.Address.PlutusCredential value = Types.Plutus.Address.PlutusCredential.Read(data); return (value, value.Value!); }),
            "bool" => (1, "80", data => { PlutusBool value = PlutusBool.Read(data); return (value, value.Value!); }),
            "option" => (0, "8102", data => { CborOption<int> value = CborOption<int>.Read(data); return (value, value.Value!); }),
            _ => (0, "814103", data => { MultisigScript value = MultisigScript.Read(data); return (value, value); })
        };

        static object? Payload(object value) => value switch
        {
            Types.Plutus.Address.VerificationKeyCredential key => Convert.ToHexString(key.VerificationKeyHash.Span),
            Some<int> some => some.Value,
            Signature signature => Convert.ToHexString(signature.KeyHash),
            _ => null
        };
    }

    [Theory]
    [InlineData("D86683008080", typeof(PlutusVoid), 2, "two-item constructor envelope", "3")]
    [InlineData("D86683008080", typeof(PlutusConstr), 2, "two-item constructor envelope", "3")]
    [InlineData("D866821B000000010000000080", typeof(PlutusVoid), 0, "constructor 0", "4294967296")]
    [InlineData("D8669F0080", typeof(PlutusVoid), 5, "end of constructor envelope", "end of input")]
    [InlineData("D8669F0080", typeof(PlutusConstr), 5, "end of constructor envelope", "end of input")]
    [InlineData("D866820180", typeof(PlutusVoid), 0, "constructor 0", "1")]
    [InlineData("D9057980", typeof(Alt128), 0, "tag 102", "1401")]
    [InlineData("", typeof(CborUnionWire), 0, "Plutus constructor tag", "end of input")]
    public void ConstructorEnvelopeErrorsHaveContext(string input, Type type, int offset, string expected, string actual)
    {
        ArgumentNullException.ThrowIfNull(type);
        byte[] wire = Convert.FromHexString(input);
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => _ = type == typeof(CborUnionWire) ? (object)CborUnionWire.PeekAlternative(wire, type.Name) : type == typeof(PlutusVoid) ? (ICborType)PlutusVoid.Read(wire) : type == typeof(PlutusConstr) ? PlutusConstr.Read(wire) : Alt128.Read(wire));
        Assert.Contains(type.Name, error.TypePath, StringComparison.Ordinal);
        Assert.Equal((offset, expected, actual), (error.Offset, error.Expected, error.Actual));
    }

    [Theory]
    [InlineData("d87980", 0UL)]
    [InlineData("d87f80", 6UL)]
    [InlineData("d9050080", 7UL)]
    [InlineData("d9057880", 127UL)]
    [InlineData("d86682188080", 128UL)]
    public void ReadIndexIsTheAlternativeSoARebuildKeepsTheConstructor(string input, ulong alternative)
    {
        byte[] wire = Convert.FromHexString(input);
        PlutusConstr read = PlutusConstr.Read(wire);
        PlutusConstr viaUnion = Assert.IsType<PlutusConstr>(PlutusData.Read(wire).Value);
        PlutusConstr rebuilt = PlutusConstr.Create(read.ConstrIndex, read.Fields);
        Assert.Equal((alternative, alternative, alternative, input), (read.ConstrIndex, viaUnion.ConstrIndex, rebuilt.ConstrIndex, Convert.ToHexStringLower(rebuilt.Raw.Span)));
    }

    [Fact]
    public void AnAlternativeOfFourBillionReadsAsAPlutusConstr() => Assert.Equal(4294967296UL, PlutusConstr.Read(Convert.FromHexString("D866821B000000010000000080")).ConstrIndex);

    [Theory]
    [InlineData(2147483648UL, "D866821A8000000080")]
    [InlineData(ulong.MaxValue, "D866821BFFFFFFFFFFFFFFFF80")]
    public void CreateWritesAndPeekFindsAWideAlternative(ulong alternative, string input)
    {
        Assert.Equal(input, Convert.ToHexString(PlutusConstr.Create(alternative, CborList.Create<PlutusData>([])).Raw.Span));
        Assert.Equal(alternative, CborUnionWire.PeekAlternative(Convert.FromHexString(input), nameof(PlutusConstr)));
    }

    [Theory]
    [InlineData("PlutusConstr", "D866821A8000000080", "2147483648")]
    [InlineData("PlutusData", "D866821A8000000080", "2147483648")]
    [InlineData("AnyAltClass", "D866821A8000000080", "2147483648")]
    [InlineData("PlutusConstr", "D866821BFFFFFFFFFFFFFFFF80", "18446744073709551615")]
    [InlineData("PlutusData", "D866821BFFFFFFFFFFFFFFFF80", "18446744073709551615")]
    [InlineData("AnyAltClass", "D866821BFFFFFFFFFFFFFFFF80", "18446744073709551615")]
    public void WideAlternativeReadsAndRebuildsTheSameBytes(string reader, string input, string alternative)
    {
        byte[] wire = Convert.FromHexString(input);
        (string index, string bytes) = reader switch
        {
            "PlutusConstr" => Rebuilt(PlutusConstr.Read(wire)),
            "PlutusData" => Described(PlutusData.Read(wire)),
            _ => Described(AnyAltClass.Read(wire))
        };
        Assert.Equal((alternative, input), (index, bytes));

        static (string Index, string Bytes) Described(ICborType value) => (value.ConstrIndex.ToString(CultureInfo.InvariantCulture), Convert.ToHexString(value.Raw.Span));
        static (string Index, string Bytes) Rebuilt(PlutusConstr read) => Described(PlutusConstr.Create(read.ConstrIndex, read.Fields));
    }

    [Fact]
    public void GeneratedConstructorsReadAndWriteTheAlternative()
    {
        AnyAlt read = AnyAlt.Read(Convert.FromHexString("D9050081182A"));
        AnyAltClass readClass = AnyAltClass.Read(Convert.FromHexString("D9050081182A"));
        MultisigScript signature = MultisigScript.Read(Convert.FromHexString("D879814103"));
        string built = Convert.ToHexString(CborSerializer.Serialize(new AnyAltClass(CborList.Create([42])) { _constrIndex = 1 }));
        string builtWide = Convert.ToHexString(CborSerializer.Serialize(new AnyAltClass(CborList.Create([42])) { _constrIndex = 128 }));
        Assert.Equal((7UL, "D9050081182A", 0UL, "D87A81182A", 7UL, "D86682188081182A"), (read.ConstrIndex, Convert.ToHexString(AnyAlt.Create(read.ConstrIndex, read.Fields).Raw.Span), signature.ConstrIndex, built, readClass.ConstrIndex, builtWide));
    }

    [Theory]
    [InlineData("D8C881182A", "200")]
    [InlineData("D9057981182A", "1401")]
    [InlineData("DB000000010000007981182A", "4294967417")]
    public void RuntimeIndexConstructorRefusesANonConstructorTag(string input, string actual)
    {
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => _ = AnyAlt.Read(Convert.FromHexString(input)));
        Assert.Equal((0, "Plutus constructor tag", actual), (error.Offset, error.Expected, error.Actual));
    }

    [Fact]
    public void PlutusConstr_Create_Empty_NoDoubleNesting()
    {
        // Constr(0, []) should produce Tag(121) + empty array
        // D879 = Tag(121), 80 = 0-element definite array
        PlutusConstr constr = PlutusConstr.Create(0, CborList.Create<PlutusData>([]));
        string hex = Convert.ToHexString(constr.Raw.ToArray());
        Assert.Equal("D87980", hex);
    }

    [Fact]
    public void PlutusConstr_Create_WithFields_NoDoubleNesting()
    {
        // Constr(0, [42]) should produce Tag(121) + 1-element array + int 42
        // D879 = Tag(121), 81 = 1-element array, 182A = int 42
        PlutusConstr constr = PlutusConstr.Create(0, CborList.Create<PlutusData>([PlutusInt64.Create(42)]));
        string hex = Convert.ToHexString(constr.Raw.ToArray());
        Assert.Equal("D87981182A", hex);
    }

    [Fact]
    public void PlutusConstr_Create_HighTag_NoDoubleNesting()
    {
        // Constr(7, [42]) should produce Tag(1280) + 1-element array + int 42
        // D90500 = Tag(1280), 81 = 1-element array, 182A = int 42
        PlutusConstr constr = PlutusConstr.Create(7, CborList.Create<PlutusData>([PlutusInt64.Create(42)]));
        string hex = Convert.ToHexString(constr.Raw.ToArray());
        Assert.Equal("D9050081182A", hex);
    }

    [Fact]
    public void PlutusConstr_Create_RoundTrip()
    {
        // Create, then read back and verify fields
        PlutusConstr constr = PlutusConstr.Create(0, CborList.Create<PlutusData>([
            PlutusInt64.Create(1),
            PlutusInt64.Create(2),
            PlutusBoundedBytes.Create(new byte[] { 0xCA, 0xFE })
        ]));

        // Read back
        PlutusConstr readBack = PlutusConstr.Read(constr.Raw);
        CborList<PlutusData> fields = readBack.Fields;
        Assert.False(fields.IsIndefinite);
        Assert.False(fields.HasSetTag);
        Assert.Equal(3, fields.Count);
    }
}

public class PlutusBigIntTests
{
    // cardano-node 11.1.3 PV11 serialiseData output (plutigo v0.12.3, commit c4a50c15),
    // verified against CostModels/manifest.json before reading.
    internal static readonly Lazy<Dictionary<string, (string Bytes, string Flat)>> NodeRows = new(() =>
    {
        string root = Path.Combine(AppContext.BaseDirectory, "TestData", "CostModels");
        const string name = "plutigo-v0.12.3/node_ground_truth_pv11.json.gz";
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "manifest.json")));
        byte[] bytes = File.ReadAllBytes(Path.Combine(root, name));
        Assert.Equal(manifest.RootElement.EnumerateArray().Single(entry => entry.GetProperty("path").GetString() == name).GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
        using MemoryStream compressed = new(bytes);
        using GZipStream gzip = new(compressed, CompressionMode.Decompress);
        using JsonDocument document = JsonDocument.Parse(gzip);
        return document.RootElement.GetProperty("serialise").EnumerateArray().ToDictionary(entry => entry.GetProperty("id").GetString()!, entry => (entry.GetProperty("bytes").GetString()!, entry.GetProperty("flat").GetString()!), StringComparer.Ordinal);
    });

    [Theory]
    [InlineData("SER-int-18446744073709551616", false, 0x01, 0x00, 9)]
    [InlineData("SER-int--18446744073709551617", true, 0x01, 0x00, 9)]
    [InlineData("SER-int-2^512", false, 0xFF, 0xFF, 64)]
    [InlineData("SER-int-2^513", false, 0x01, 0x00, 65)]
    [InlineData("SER-int-2^521neg", true, 0xFF, 0xFF, 65)]
    [InlineData("SER-int-2^521", false, 0x01, 0x00, 66)]
    [InlineData("SER-int-2^4097", false, 0x01, 0x00, 513)]
    public void BigIntegerWritesTheNodeForm(string row, bool negative, int first, int rest, int length)
    {
        byte[] magnitude = [(byte)first, .. Enumerable.Repeat((byte)rest, length - 1)];
        string expected = NodeRows.Value[row].Bytes;
        PlutusData built = negative ? PlutusBigNint.Create(magnitude) : PlutusBigUint.Create(magnitude);
        Assert.Equal(expected, Convert.ToHexStringLower(built.Raw.Span));
        Assert.Equal("d87981" + expected, Convert.ToHexStringLower(PlutusConstr.Create(0, CborList.Create([built])).Raw.Span));
        PlutusData read = CborSerializer.Deserialize<PlutusData>(Convert.FromHexString(expected));
        ReadOnlyMemory<byte> value = negative ? Assert.IsType<PlutusBigNint>(read.Value).Value : Assert.IsType<PlutusBigUint>(read.Value).Value;
        Assert.Equal(magnitude, value.ToArray());
        Assert.Equal(expected, Convert.ToHexStringLower(CborSerializer.Serialize(read)));
    }

    [Fact]
    public void NegativeBigIntegerOf64BytesStaysDefinite()
    {
        // PlutusCore/Data.hs:186: encodeBs writes 64 bytes or fewer as one definite byte string.
        byte[] magnitude = [.. Enumerable.Repeat((byte)0xFF, 64)];
        PlutusBigNint built = PlutusBigNint.Create(magnitude);
        Assert.Equal("c35840" + new string('f', 128), Convert.ToHexStringLower(built.Raw.Span));
        Assert.Equal(magnitude, Assert.IsType<PlutusBigNint>(CborSerializer.Deserialize<PlutusData>(built.Raw).Value).Value.ToArray());
    }

    [Fact]
    public void ReadBigIntegerKeepsItsBytes()
    {
        // ByteWireForms.json:12 (conway.cddl:346-362): 3-byte magnitude in 1+2 chunks, never emitted by Create.
        PlutusBigUint read = Assert.IsType<PlutusBigUint>(CborSerializer.Deserialize<PlutusData>(Convert.FromHexString("c25f4182420102ff")).Value);
        Assert.Equal("820102", Convert.ToHexStringLower(read.Value.Span));
        Assert.Equal("c25f4182420102ff", Convert.ToHexStringLower(CborSerializer.Serialize(read)));
        Assert.Equal("d87981c25f4182420102ff", Convert.ToHexStringLower(PlutusConstr.Create(0, CborList.Create<PlutusData>([read])).Raw.Span));
    }
}

public class PlutusConstrBytesTests
{
    [Theory]
    [InlineData("SER-bytes-63", 63)]
    [InlineData("SER-bytes-64", 64)]
    [InlineData("SER-bytes-65", 65)]
    [InlineData("SER-bytes-129", 129)]
    [InlineData("SER-bytes-1000", 1000)]
    public void ConstrByteStringsWriteTheNodeForm(string row, int length)
    {
        byte[] bytes = [.. Enumerable.Repeat((byte)0xAB, length)];
        string node = PlutusBigIntTests.NodeRows.Value[row].Bytes;
        string signature = $"d8799f{node}ff";
        Assert.Equal(signature, Convert.ToHexStringLower(CborSerializer.Serialize(new Signature(bytes))));
        // A credential is a constructor with a field, which Aiken's serialise_data writes 9f..ff (Blueprint.Test CreateVerificationKeyCredential).
        Types.Plutus.Address.VerificationKeyCredential key = Types.Plutus.Address.VerificationKeyCredential.Create(bytes);
        Assert.Equal($"d8799f{node}ff", Convert.ToHexStringLower(key.Raw.Span));
        Assert.Equal(bytes, key.VerificationKeyHash.ToArray());
        Assert.Equal($"d8798281{node}a1{node}{node}",
            Convert.ToHexStringLower(CborSerializer.Serialize(new ByteCollections([bytes], new() { [bytes] = bytes }))));
        Signature read = CborSerializer.Deserialize<Signature>(Convert.FromHexString(signature));
        Assert.Equal(bytes, read.KeyHash);
        Assert.Equal(signature, Convert.ToHexStringLower(CborSerializer.Serialize(read)));
    }

    [Fact]
    public void ReadDatumKeepsItsDefiniteBytes()
    {
        // The old writer emitted one definite 65-byte string, which the reader still accepts.
        string input = "d8799f5841" + string.Concat(Enumerable.Repeat("ab", 65)) + "ff";
        Signature read = CborSerializer.Deserialize<Signature>(Convert.FromHexString(input));
        Assert.Equal(65, read.KeyHash.Length);
        Assert.Equal(input, Convert.ToHexStringLower(CborSerializer.Serialize(read)));
        Assert.Equal($"d87a8181{input}", Convert.ToHexStringLower(CborSerializer.Serialize(new AllOf(CborList.Create<MultisigScript>([read])))));
    }
}

public class DatumTests
{
    [Fact]
    public void PlutusAddressWithAPointerStakeCredentialGivesItsReference()
    {
        // Aiken's serialise_data of Address { VerificationKey(#"aabb.."), Some(Pointer { 1, 2, 3 }) }: each constructor with fields is 9f..ff.
        byte[] bytes = Convert.FromHexString("D8799FD8799F581CAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDFFD8799FD87A9F010203FFFFFF");
        Types.Plutus.Address.PlutusAddress address = Types.Plutus.Address.PlutusAddress.Read(bytes);
        Some<Types.Plutus.Address.Referenced<Types.Plutus.Address.PlutusCredential>> some =
            Assert.IsType<Some<Types.Plutus.Address.Referenced<Types.Plutus.Address.PlutusCredential>>>(address.StakeCredential.Value);
        Types.Plutus.Address.PointerRef<Types.Plutus.Address.PlutusCredential> pointer = Assert.IsType<Types.Plutus.Address.PointerRef<Types.Plutus.Address.PlutusCredential>>(some.Value.Value);
        Assert.Equal((1UL, 2UL, 3UL), (pointer.SlotNumber, pointer.TransactionIndex, pointer.CertificateIndex));
        Types.Plutus.Address.PointerRef<Types.Plutus.Address.PlutusCredential> rebuiltPointer = Types.Plutus.Address.PointerRef<Types.Plutus.Address.PlutusCredential>.Create(
            pointer.SlotNumber, pointer.TransactionIndex, pointer.CertificateIndex);
        Some<Types.Plutus.Address.Referenced<Types.Plutus.Address.PlutusCredential>> rebuiltStake = Some<Types.Plutus.Address.Referenced<Types.Plutus.Address.PlutusCredential>>.Create(rebuiltPointer);
        Assert.Equal(bytes, Types.Plutus.Address.PlutusAddress.Create(address.PaymentCredential, rebuiltStake).Raw.ToArray());
    }

    // Aiken's serialise_data of Address { VerificationKey(#"aabb.."), None }, as Blueprint.Test CreateAddressNoStake pins it: each
    // constructor with fields is 9f..ff, and None, which has none, stays d87a80. An address read in the definite form keeps its bytes.
    [Fact]
    public void AFreshPlutusAddressWritesAikensBytes()
    {
        byte[] hash = Convert.FromHexString("AABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDD");
        Types.Plutus.Address.PlutusAddress fresh = new(Types.Plutus.Address.VerificationKeyCredential.Create(hash),
            None<Types.Plutus.Address.Referenced<Types.Plutus.Address.PlutusCredential>>.Create());
        Assert.Equal("D8799FD8799F581CAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDFFD87A80FF", Convert.ToHexString(CborSerializer.Serialize(fresh)));
        byte[] definite = Convert.FromHexString("D87982D87981581CAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDAABBCCDDD87A80");
        Assert.Equal(definite, CborSerializer.Serialize(Types.Plutus.Address.PlutusAddress.Read(definite)));
    }

    [Theory]
    [InlineData("d8799f581c64f35d26b237ad58e099041bc14c687ea7fdc58969d7d5b66e2540ef9f9f4040ff9f581cc48cbb3d5e57ed56e276bc45f99ab39abe94e6cd7ac39fb402da47ad480014df105553444dffff1b000000c1972014fa183c183cd8799fd8799f581c0bc4df2c05da7920fe0825b68f83fd96d84f215da6ef360f7057ad83ffff001a402fc340ff")]
    public void SundaeSwapPoolDatumDecodingTest(string cborHex)
    {
        // Convert hex to bytes
        byte[] cborBytes = Convert.FromHexString(cborHex);
        // Deserialize the CBOR data
        SundaeSwapPoolDatum poolDatum = CborSerializer.Deserialize<SundaeSwapPoolDatum>(cborBytes);
        // Verify pool identifier
        Assert.NotNull(poolDatum);
        Assert.Equal(28, poolDatum.Identifier.Length);
        Assert.Equal("64F35D26B237AD58E099041BC14C687EA7FDC58969D7D5B66E2540EF", Convert.ToHexString(poolDatum.Identifier).ToUpperInvariant());

        // Verify assets
        Assert.Equal(2, poolDatum.Assets.Count);

        // First asset should be ADA (empty policy and name)
        AssetClass asset1 = poolDatum.Assets[0];
        Assert.Empty(asset1.PolicyId);
        Assert.Empty(asset1.AssetName);

        // Second asset should be SDAM token
        AssetClass asset2 = poolDatum.Assets[1];
        Assert.Equal("C48CBB3D5E57ED56E276BC45F99AB39ABE94E6CD7AC39FB402DA47AD", Convert.ToHexString(asset2.PolicyId).ToUpperInvariant());
        Assert.Equal("0014DF105553444D", Convert.ToHexString(asset2.AssetName).ToUpperInvariant());
        // Verify other pool parameters
        Assert.Equal(831464150266UL, poolDatum.CirculatingLp);
        Assert.Equal(60UL, poolDatum.BidFeesPerTenThousand); // 0.6%
        Assert.Equal(60UL, poolDatum.AskFeesPerTenThousand); // 0.6%
        Assert.Equal(0UL, poolDatum.MarketOpen); // Market is open
        Assert.Equal(1076872000UL, poolDatum.ProtocolFees);
        // Verify fee manager
        Some<MultisigScript> feeManager = Assert.IsType<Some<MultisigScript>>(poolDatum.FeeManager.Value);
        Signature signature = Assert.IsType<Signature>(feeManager.Value);
        Assert.Equal("0BC4DF2C05DA7920FE0825B68F83FD96D84F215DA6EF360F7057AD83", Convert.ToHexString(signature.KeyHash).ToUpperInvariant());
    }
    [Theory]
    [InlineData("d8799f581c64f35d26b237ad58e099041bc14c687ea7fdc58969d7d5b66e2540ef9f9f4040ff9f581cc48cbb3d5e57ed56e276bc45f99ab39abe94e6cd7ac39fb402da47ad480014df105553444dffff1b000000c1972014fa183c183cd8799fd8799f581c0bc4df2c05da7920fe0825b68f83fd96d84f215da6ef360f7057ad83ffff001a402fc340ff")]
    public void SundaeSwapPoolDatumRoundTripTest(string originalHex)
    {
        // Convert hex to bytes
        byte[] originalBytes = Convert.FromHexString(originalHex);

        // Deserialize the CBOR data
        SundaeSwapPoolDatum poolDatum = CborSerializer.Deserialize<SundaeSwapPoolDatum>(originalBytes);
        PlutusData plutusDataDatum = CborSerializer.Deserialize<PlutusData>(originalBytes);

        // Re-serialize
        byte[] reserializedBytes = CborSerializer.Serialize(poolDatum);
        string reserializedHex = Convert.ToHexString(reserializedBytes).ToUpperInvariant();
        string plutusDataHex = Convert.ToHexString(CborSerializer.Serialize(plutusDataDatum)).ToUpperInvariant();

        // They should match
        ArgumentNullException.ThrowIfNull(originalHex);
        Assert.Equal(originalHex.ToUpperInvariant(), reserializedHex);
        Assert.Equal(originalHex.ToUpperInvariant(), plutusDataHex);
    }

    // CIP-68: datum = #6.121([metadata, version, extra]), extra required, "at least Unit/Void: #6.121([])"; the metadata maps
    // the CIP's key "name" to its example bytes "SpaceBud". Written fresh, the fields take the form of Aiken's serialise_data (9f..ff;
    // the empty extra stays d87980, as Aiken writes it); the definite form an older writer gave reads back as it was.
    [Fact]
    public void Cip68AlwaysWritesItsThreeFields()
    {
        PlutusData metadata = PlutusData.Read(Convert.FromHexString("A1446E616D65485370616365427564"));
        Types.Plutus.Cip68<PlutusVoid> datum = new(metadata, 1, new PlutusVoid());
        Assert.Equal("D8799FA1446E616D6548537061636542756401D87980FF", Convert.ToHexString(CborSerializer.Serialize(datum)));

        byte[] definite = Convert.FromHexString("D87983A1446E616D6548537061636542756401D87980");
        Types.Plutus.Cip68<PlutusVoid> read = CborSerializer.Deserialize<Types.Plutus.Cip68<PlutusVoid>>(definite);
        Assert.Equal(1, read.Version);
        Assert.Equal(definite, InlineDatumOption.From(read).Data.Value.ToArray());
    }

    // InlineDatumOption.From reads the datum to its leaves: a bool, text, a float or null below the top is refused.
    [Theory]
    [InlineData("D87981F5")]
    [InlineData("D8798163616263")]
    [InlineData("D87981FB3FF0000000000000")]
    [InlineData("D87981F6")]
    [InlineData("D879819FD87A81A101F5FF")]
    public void InlineDatumRefusesALeafThatIsNotPlutusData(string datum)
    {
        PlutusData read = PlutusData.Read(Convert.FromHexString(datum));
        _ = Assert.Throws<CborDecodeException>(() => _ = InlineDatumOption.From(read));
    }

    [Fact]
    public void InlineDatumKeepsDataThatIsPlutusDataToItsLeaves()
    {
        byte[] bytes = Convert.FromHexString("D879819FD87A81A10102FF");
        Assert.Equal(bytes, InlineDatumOption.From(PlutusData.Read(bytes)).Data.Value.ToArray());
    }

    // The node's Plutus data holds no byte string, nor chunk of an indefinite one, over 64 bytes, in a bignum too (PlutusCore/Data.hs
    // decodeBoundedBytes), and an inline datum is its tag-24 bytes in full (cardano-ledger Plutus/Data.hs makeBinaryDataM). Rows: 65
    // bytes in one string; a 65-byte chunk in a constructor field; a bignum of 65 bytes; a second item after the datum.
    [Theory]
    [InlineData("5841", 65, "")]
    [InlineData("D879815F5841", 65, "FF")]
    [InlineData("C25841", 65, "")]
    [InlineData("0000", 0, "")]
    public void InlineDatumRefusesWhatNoNodeDecodes(string head, int count, string tail)
    {
        byte[] datum = Convert.FromHexString(head + string.Concat(Enumerable.Repeat("AB", count)) + tail);
        _ = Assert.Throws<CborDecodeException>(() => _ = InlineDatumOption.From(new CborAny(datum)));
    }

    // 64 bytes in one string, and 65 in chunks of at most 64 as the library writes them, are Plutus data.
    [Theory]
    [InlineData("5840", 64, "")]
    [InlineData("5F5840", 64, "41ABFF")]
    public void InlineDatumKeepsBytesOfAtMost64InEachChunk(string head, int count, string tail)
    {
        byte[] datum = Convert.FromHexString(head + string.Concat(Enumerable.Repeat("AB", count)) + tail);
        Assert.Equal(datum, InlineDatumOption.From(new CborAny(datum)).Data.Value.ToArray());
    }
}
