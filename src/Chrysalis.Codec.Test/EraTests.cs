using System.Buffers;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Network.Cbor.ChainSync;
using Chrysalis.Network.Cbor.LocalStateQuery;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Test;

/// <summary>
/// Tests for Shelley, Allegra, and Mary era blocks adopted from Pallas test fixtures.
/// All blocks are in era-tagged format [era_number, block_body] sourced from
/// https://github.com/txpipe/pallas/tree/main/test_data.
/// </summary>
public class EraTests
{
    private static byte[] LoadTestBlock(string filename)
    {
        string hex = File.ReadAllText(Path.Combine("TestData", filename)).Trim();
        return Convert.FromHexString(hex);
    }

    [Theory]
    [InlineData(9UL)]
    [InlineData(255UL)]
    [InlineData(ulong.MaxValue)]
    public void UnknownBlockTagFailsBeforePayloadMaterialization(ulong tag)
    {
        byte[] raw = EnvelopeBytes(tag, BlockBody());
        UnknownEraException exception = Assert.Throws<UnknownEraException>(() => CborSerializer.Deserialize<BlockWithEra>(raw));
        AssertUnknown(exception.Value, tag, EraEnvelope.Block, raw);
        Assert.Null(exception.Point);
        _ = Assert.Throws<UnknownEraException>(() => BlockWithEra.Read(raw));
        _ = Assert.Throws<UnknownEraException>(() => CborSerializer.Deserialize<BlockWithEra>(raw, out _));
        AssertRuntimeReadersReject(raw, typeof(BlockWithEra));
        AssertRuntimeReadersReject(raw, typeof(BlockWithEra?));
        (ulong Slot, ReadOnlyMemory<byte> Hash) point = (42UL, new byte[32]);
        UnknownEraException contextual = Assert.Throws<UnknownEraException>(() => BlockWithEra.Read(raw, point));
        Assert.Equal(point, contextual.Point);
        byte[] preserved = [.. raw];
        raw.AsSpan().Clear();
        Assert.Equal(preserved, exception.Raw.ToArray());
        Assert.Equal(tag, exception.WireTag);
    }

    [Theory]
    [InlineData(8UL)]
    [InlineData(255UL)]
    [InlineData(ulong.MaxValue)]
    public void UnknownHeaderTagFailsBeforePayloadMaterialization(ulong tag)
    {
        byte[] raw = EnvelopeBytes(tag, HeaderBody());
        UnknownEraException exception = Assert.Throws<UnknownEraException>(() => CborSerializer.Deserialize<N2NBlockHeader>(raw));
        AssertUnknown(exception.Value, tag, EraEnvelope.Header, raw);
        Assert.Null(exception.Point);
        _ = Assert.Throws<UnknownEraException>(() => N2NBlockHeader.Read(raw));
        _ = Assert.Throws<UnknownEraException>(() => CborSerializer.Deserialize<N2NBlockHeader>(raw, out _));
        AssertRuntimeReadersReject(raw, typeof(N2NBlockHeader));
        AssertRuntimeReadersReject(raw, typeof(N2NBlockHeader?));
        (ulong Slot, ReadOnlyMemory<byte> Hash) point = (42UL, new byte[32]);
        UnknownEraException contextual = Assert.Throws<UnknownEraException>(() => N2NBlockHeader.Read(raw, point));
        Assert.Equal(point, contextual.Point);
        byte[] preserved = [.. raw];
        raw.AsSpan().Clear();
        Assert.Equal(preserved, exception.Raw.ToArray());
        Assert.Equal(tag, exception.WireTag);
    }

    [Theory]
    [InlineData(9UL)]
    [InlineData(255UL)]
    [InlineData(ulong.MaxValue)]
    public void UnknownBlockRawModeNeverReturnsADecodedBlock(ulong tag)
    {
        byte[] raw = EnvelopeBytes(tag, BlockBody());
        byte[] followed = [.. raw, 0xf6];
        (ulong Slot, ReadOnlyMemory<byte> Hash) point = (42UL, new byte[32]);
        UnknownEra value = BlockWithEra.ReadUnknownEra(followed, point);
        AssertUnknown(value, tag, EraEnvelope.Block, raw);
        Assert.Equal(point, value.Point);
        Assert.False((object)value is Block);
        Assert.Equal(raw, CborSerializer.Serialize(value));
        _ = Assert.Throws<ArgumentException>(() => BlockWithEra.ReadUnknownEra(EnvelopeBytes(7, BlockBody())));
        followed.AsSpan().Clear();
        Assert.Equal(raw, value.Raw.ToArray());
    }

    [Theory]
    [InlineData(8UL)]
    [InlineData(255UL)]
    [InlineData(ulong.MaxValue)]
    public void UnknownHeaderRawModeNeverReturnsADecodedHeader(ulong tag)
    {
        byte[] raw = EnvelopeBytes(tag, HeaderBody());
        (ulong Slot, ReadOnlyMemory<byte> Hash) point = (42UL, new byte[32]);
        UnknownEra value = N2NBlockHeader.ReadUnknownEra(raw, point);
        AssertUnknown(value, tag, EraEnvelope.Header, raw);
        Assert.Equal(point, value.Point);
        Assert.False((object)value is ByronN2NHeader or ShelleyN2NHeader);
        Assert.Equal(raw, CborSerializer.Serialize(value));
        _ = Assert.Throws<ArgumentException>(() => N2NBlockHeader.ReadUnknownEra(EnvelopeBytes(7, HeaderBody())));
        byte[] preserved = [.. raw];
        raw.AsSpan().Clear();
        Assert.Equal(preserved, value.Raw.ToArray());
    }

    [Theory]
    [InlineData(typeof(BlockWithEra))]
    [InlineData(typeof(N2NBlockHeader))]
    public void SupportedEraConstantsMatchEveryUnionHint(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        FieldInfo? limit = type.GetField("MaxSupportedEraTag", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(limit);
        ulong maximum = Assert.IsType<ulong>(limit.GetRawConstantValue());
        ulong[] declared = [.. type.GetProperties()
            .SelectMany(property => property.GetCustomAttributes<CborUnionHintAttribute>())
            .Select(hint => checked((ulong)hint.DiscriminantValue)).Distinct().Order()];
        Assert.Equal(Enumerable.Range(0, checked((int)maximum + 1)).Select(value => (ulong)value), declared);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstEnvelopeReadAllocatesOnlyItsBoxedResult(bool header)
    {
        byte[] bytes = header ? EnvelopeBytes(1, HeaderBody()) : LoadEraFixture(EraFixture("shelley1.block"));
        Type type = header ? typeof(N2NBlockHeader) : typeof(BlockWithEra);
        Assert.Equal(72, AllocationAssert.MeasureCold(() => FirstReadAllocations(type, bytes)));
    }

    private static long FirstReadAllocations(Type type, ReadOnlyMemory<byte> bytes)
    {
        InternUserStrings(type.Assembly.Location);
        AssemblyLoadContext isolated = new(name: null, isCollectible: true);
        isolated.Resolving += (context, name) => name.Name is "Chrysalis.Codec" or "Chrysalis.Network"
            ? context.LoadFromAssemblyPath(Path.Combine(Path.GetDirectoryName(type.Assembly.Location)!, name.Name + ".dll"))
            : null;
        try
        {
            Assembly assembly = isolated.LoadFromAssemblyPath(type.Assembly.Location);
            Type fresh = assembly.GetType(type.FullName!, throwOnError: true)!;
            MethodInfo read = fresh.GetMethod("Read", [typeof(ReadOnlyMemory<byte>)])!;
            ParameterExpression data = Expression.Parameter(typeof(ReadOnlyMemory<byte>));
            Func<ReadOnlyMemory<byte>, object> invoke = Expression.Lambda<Func<ReadOnlyMemory<byte>, object>>(
                Expression.Convert(Expression.Call(read, data), typeof(object)), data).Compile();
            // Prepare the entry point without calling it; the measurement is still the first decode.
            RuntimeHelpers.PrepareMethod(read.MethodHandle);
            // The entry point forwards to Read(data, out _): prepare that too, or the runtime's one-time work for it is measured (264 B on .NET 11.0.1).
            MethodInfo decode = fresh.GetMethod("Read", [typeof(ReadOnlyMemory<byte>), typeof(int).MakeByRefType()])!;
            RuntimeHelpers.PrepareMethod(decode.MethodHandle);
            object? result = null;
            long allocated = AllocationAssert.MeasureOnce(() => result = invoke(bytes));
            GC.KeepAlive(result);
            return allocated;
        }
        finally
        {
            isolated.Unload();
        }
    }

    private static void InternUserStrings(string assemblyPath)
    {
        using FileStream stream = File.OpenRead(assemblyPath);
        using PEReader pe = new(stream, PEStreamOptions.LeaveOpen);
        MetadataReader metadata = pe.GetMetadataReader();
        for (UserStringHandle handle = metadata.GetNextHandle(default(UserStringHandle));
            !handle.IsNil;
            handle = metadata.GetNextHandle(handle))
        {
            _ = string.Intern(metadata.GetUserString(handle));
        }
    }

    [Theory]
    [InlineData("9FTTF600FF")]
    [InlineData("9FTTFF")]
    [InlineData("83TTF600")]
    [InlineData("81TTF6")]
    [InlineData("80TTF6")]
    [InlineData("80")]
    [InlineData("9FFF")]
    public void SupportedEnvelopesRejectWrongCardinalityInBothForms(string shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        foreach ((bool header, string tag) in new[] { (false, "07"), (false, "08"), (true, "06") })
        {
            byte[] bytes = Convert.FromHexString(shape.Replace("TT", tag, StringComparison.Ordinal));
            _ = Assert.Throws<CborDecodeException>(() => ReadEraEnvelope(bytes, header, false));
        }
    }

    public static IEnumerable<object[]> MalformedUnknownEnvelopes()
    {
        string[] shapes = ["9FTTFF", "9FTTF600FF", "9FTTF6", "81TT", "83TTF600", "82TT", "82TTFF"];
        foreach (string shape in shapes)
        {
            foreach (bool header in new[] { false, true })
            {
                foreach (bool rawMode in new[] { false, true })
                {
                    yield return [header, rawMode, shape.Replace("TT", header ? "08" : "09", StringComparison.Ordinal)];
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(MalformedUnknownEnvelopes))]
    public void MalformedUnknownEnvelopesAreNotReportedAsUnprocessedValues(bool header, bool rawMode, string hex)
    {
        byte[] bytes = Convert.FromHexString(hex);
        Exception? exception = Record.Exception(() => _ = ReadEraEnvelope(bytes, header, rawMode));
        Assert.NotNull(exception);
        Assert.IsNotType<UnknownEraException>(exception);
    }

    [Theory]
    [InlineData(false, "9F09F6FF")]
    [InlineData(true, "9F08F6FF")]
    [InlineData(false, "8209F6")]
    [InlineData(true, "8208F6")]
    public void ValidUnknownEnvelopesRetainTheCompleteEnvelopeWithoutTrailingInput(bool header, string hex)
    {
        byte[] bytes = Convert.FromHexString(hex);
        byte[] followed = [.. bytes, 0x00];
        UnknownEraException exception = Assert.Throws<UnknownEraException>(() => ReadEraEnvelope(followed, header, false));
        Assert.Equal(bytes, exception.Raw.ToArray());
        UnknownEra raw = Assert.IsType<UnknownEra>(ReadEraEnvelope(followed, header, true));
        Assert.Equal(bytes, raw.Raw.ToArray());
    }

    private static ICborType ReadEraEnvelope(byte[] bytes, bool header, bool rawMode)
    {
        if (rawMode)
        {
            return header ? N2NBlockHeader.ReadUnknownEra(bytes) : BlockWithEra.ReadUnknownEra(bytes);
        }
        return header ? N2NBlockHeader.Read(bytes) : BlockWithEra.Read(bytes);
    }

    [Theory]
    [InlineData("shelley1.block", typeof(AlonzoCompatibleBlock))]
    [InlineData("preprod-conway.block.cbor", typeof(ConwayBlock))]
    public void SupportedEnvelopesRetainGoldenBytesAndDistinctWireNumberings(string file, Type blockType)
    {
        JsonElement fixture = EraFixture(file);
        byte[] bytes = LoadEraFixture(fixture);
        BlockWithEra block = CborSerializer.Deserialize<BlockWithEra>(bytes, out int consumed);
        Assert.Equal(bytes.Length, consumed);
        Assert.Equal(fixture.GetProperty("blockTag").GetInt32(), block.EraNumber);
        Assert.IsType(blockType, block.Block.Value);
        Assert.Equal(bytes, CborSerializer.Serialize(block));
        byte[] headerBytes = EnvelopeBytes(fixture.GetProperty("headerTag").GetUInt64(), HeaderBody(bytes));
        N2NBlockHeader header = CborSerializer.Deserialize<N2NBlockHeader>(headerBytes);
        Assert.Equal(fixture.GetProperty("headerTag").GetInt32(), header.EraTag);
        Assert.True(header.Header is ShelleyN2NHeader);
        Assert.Equal(headerBytes, CborSerializer.Serialize(header));
    }

    private static JsonElement EraFixture(string file)
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine("TestData", "unknown-era-manifest.json")));
        return manifest.RootElement.EnumerateArray().Single(entry => entry.GetProperty("path").GetString() == file).Clone();
    }

    private static byte[] LoadEraFixture(JsonElement fixture)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine("TestData", fixture.GetProperty("path").GetString()!));
        Assert.Equal(fixture.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
        return fixture.GetProperty("binary").GetBoolean() ? bytes : Convert.FromHexString(System.Text.Encoding.UTF8.GetString(bytes).Trim());
    }

    [Theory]
    [InlineData(typeof(ConwayBlock))]
    public void NonEraErrorsKeepExistingWrapping(Type type)
    {
        byte[] malformed = [0xff];
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => CborSerializer.Deserialize<ConwayBlock>(malformed));
        _ = Assert.IsType<SAIB.Cbor.CborException>(error.InnerException);
        _ = Assert.Throws<CborDecodeException>(() => GenericSerializationUtil.Read(malformed, type));
        _ = Assert.Throws<CborDecodeException>(() => GenericSerializationUtil.ReadAnyWithConsumed(malformed, type, out _));
    }

    private static void AssertRuntimeReadersReject(byte[] raw, Type type)
    {
        _ = Assert.Throws<UnknownEraException>(() => GenericSerializationUtil.Read(raw, type));
        _ = Assert.Throws<UnknownEraException>(() => GenericSerializationUtil.ReadAnyWithConsumed(raw, type, out _));
    }

    private static void AssertUnknown(UnknownEra value, ulong tag, EraEnvelope envelope, byte[] raw)
    {
        Assert.Equal(tag, value.WireTag);
        Assert.Equal(envelope, value.Envelope);
        Assert.Equal(raw, value.Raw.ToArray());
    }

    private static ReadOnlyMemory<byte> BlockBody()
    {
        CborReader reader = new(LoadEraFixture(EraFixture("shelley1.block")));
        reader.ReadBeginArray();
        _ = reader.ReadSize();
        _ = reader.ReadUInt64();
        return reader.ReadDataItem().ToArray();
    }

    private static ReadOnlyMemory<byte> HeaderBody() => HeaderBody(LoadEraFixture(EraFixture("shelley1.block")));

    private static ReadOnlyMemory<byte> HeaderBody(byte[] bytes)
    {
        BlockWithEra block = CborSerializer.Deserialize<BlockWithEra>(bytes);
        ReadOnlyMemory<byte> header = block.Block switch
        {
            AlonzoCompatibleBlock shelley => shelley.Header.Raw,
            ConwayBlock conway => conway.Header.Raw,
            _ => throw new InvalidOperationException("The fixture is not a Shelley or Conway block.")
        };
        ArrayBufferWriter<byte> output = new();
        CborWriter writer = new(output);
        writer.WriteSemanticTag(24);
        writer.WriteByteString(header.Span);
        return output.WrittenMemory;
    }

    private static byte[] EnvelopeBytes(ulong tag, ReadOnlyMemory<byte> body)
    {
        ArrayBufferWriter<byte> prefix = new();
        CborWriter writer = new(prefix);
        writer.WriteBeginArray(2);
        writer.WriteUInt64(tag);
        return [.. prefix.WrittenSpan, .. body.Span];
    }

    // --- Dijkstra (C5): both sides of the fork, from the captured window (DJ, cardano-node 11.2.1; its manifest pins every file) ---

    // Heights 64737 and 64738 are Conway (header tag 6), 64739 and 64740 the first Dijkstra blocks (header tag 7, block tag 8).
    // Tags, slots and hashes are manifest.json's and README.md's values, not read back from the code under test.
    [Theory]
    [InlineData(64737UL, 6, "Conway", 1295939UL, "71f17fd978ffc88d6e8fccbe3dcfd95d0a9171a3e9563a0b3c396331fda1b2b3", "f4ca78c71edc32ce825c75628dd98ce773f0ad7ce51a66d2f4e18bc696e8fc9f", "c3a8293e881f8412dee0a4fbe7616858ec25ef737708a66193ee9536d65415d0")]
    [InlineData(64738UL, 6, "Conway", 1295959UL, "f14caba43c84e11a6c79b1063ea4d00bcc02fb766e3212c06ab466e84fd20541", "3a8157fc6d69aace4bc287f91c56b470cea01144a8b94b2ea6cf599078786253", "8e3d91de3e56a26ddd164b693338ec94763027eb331d022dc27e8a47c408311a")]
    [InlineData(64739UL, 7, "Dijkstra", 1296023UL, "060b416fd53c32e94b6e45a2b03dd01dcdc914702cefe8993d4a205f471a476a", "ca39c9e8bef9a2923c9f684ddb6134915a974561b669d239bd9790bad073627b", "f141b922250ffbf1946f03d6944fd021732901b0e42333ef76d98ff18f7d8504")]
    [InlineData(64740UL, 7, "Dijkstra", 1296115UL, "d2bee64317cd514bfbaa2e9b0322d6ce73c62c4a80c17f952c06b667f67e63d2", "b8964a59eec7a0d4934e4c9e26d1d7fb8bf5e974d963e3bc35c542bc98fcf451", "a370d1e6b2b4caa3e77410d7ede386fcd4f21283ee782638600696260c451f3f")]
    public void HeaderDecodesOnBothSidesOfTheFork(ulong height, int tag, string era, ulong slot, string hash, string wireSha256, string headerSha256)
    {
        byte[] wire = DijkstraGolden($"{height}.chain-sync.cbor", wireSha256);
        byte[] headerBytes = DijkstraGolden($"{height}.header.cbor", headerSha256);
        N2NMessageRollForward forward = Assert.IsType<N2NMessageRollForward>(CborSerializer.Deserialize<MessageNextResponse>(wire));
        Assert.Equal(tag, forward.Payload.EraTag);
        Assert.True(forward.Payload.Header is ShelleyN2NHeader);
        byte[] payload = forward.Payload.Raw.ToArray();
        Assert.Equal(wire[2..(2 + payload.Length)], payload);
        Assert.Equal(payload, CborSerializer.Serialize(forward.Payload));
        _ = Assert.Throws<ArgumentException>(() => N2NBlockHeader.ReadUnknownEra(payload));
        ChainSyncHeader decoded = ChainSyncHeader.Decode(payload);
        Assert.Equal(tag, decoded.Variant);
        Assert.Equal(era, decoded.Era);
        Assert.Equal(headerBytes, decoded.HeaderCbor.ToArray());
        ChainPoint point = decoded.ExtractPoint();
        Assert.Equal(slot, point.Slot);
        Assert.Equal(height, point.BlockNumber);
        Assert.Equal(hash, Convert.ToHexStringLower(point.Hash));
    }

    // Era is the hard-fork index, and QueryEra is its public twin for query callers: both run from Byron 0 to Dijkstra 7.
    [Theory]
    [InlineData(typeof(Era))]
    [InlineData(typeof(QueryEra))]
    public void EraEnumerationsEndAtDijkstra(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        string[] names = ["Byron", "Shelley", "Allegra", "Mary", "Alonzo", "Babbage", "Conway", "Dijkstra"];
        Assert.Equal(names, Enum.GetNames(type));
        Assert.Equal(Enumerable.Range(0, names.Length), Enum.GetValuesAsUnderlyingType(type).Cast<int>());
    }

    // The name comes from the tag alone: no header is decoded on the way.
    [Fact]
    public void HeaderTagSevenIsNamedDijkstra()
    {
        Assert.Equal("Conway", new ChainSyncHeader(6, null, default).Era);
        Assert.Equal("Dijkstra", new ChainSyncHeader(7, null, default).Era);
    }

    internal static byte[] DijkstraGolden(string name, string sha256) => FreshReencodeTests.Verified(
        Path.Combine(FreshReencodeTests.RepositoryRoot(), "src", "Chrysalis.IntegrationTests", "Golden", "Dijkstra", name), sha256);

    // --- Deserialization ---

    [Fact]
    public void DeserializeShelleyBlock()
    {
        byte[] cborRaw = LoadTestBlock("shelley1.block");

        BlockWithEra blockWithEra = CborSerializer.Deserialize<BlockWithEra>(cborRaw);

        Assert.Equal(2, blockWithEra.EraNumber);
        _ = Assert.IsType<AlonzoCompatibleBlock>(blockWithEra.Block.Value);
    }

    [Fact]
    public void DeserializeAllegraBlock()
    {
        byte[] cborRaw = LoadTestBlock("allegra1.block");

        BlockWithEra blockWithEra = CborSerializer.Deserialize<BlockWithEra>(cborRaw);

        Assert.Equal(3, blockWithEra.EraNumber);
        _ = Assert.IsType<AlonzoCompatibleBlock>(blockWithEra.Block.Value);
    }

    [Fact]
    public void DeserializeMaryBlock()
    {
        byte[] cborRaw = LoadTestBlock("mary1.block");

        BlockWithEra blockWithEra = CborSerializer.Deserialize<BlockWithEra>(cborRaw);

        Assert.Equal(4, blockWithEra.EraNumber);
        _ = Assert.IsType<AlonzoCompatibleBlock>(blockWithEra.Block.Value);
    }

    // --- Isomorphic round-trips ---

    [Fact]
    public void ShelleyBlockIsomorphicRoundTrip()
    {
        byte[] cborRaw = LoadTestBlock("shelley1.block");

        BlockWithEra blockWithEra = CborSerializer.Deserialize<BlockWithEra>(cborRaw);
        byte[] serialized = CborSerializer.Serialize(blockWithEra);

        Assert.Equal(Convert.ToHexString(cborRaw), Convert.ToHexString(serialized));
    }

    [Fact]
    public void AllegraBlockIsomorphicRoundTrip()
    {
        byte[] cborRaw = LoadTestBlock("allegra1.block");

        BlockWithEra blockWithEra = CborSerializer.Deserialize<BlockWithEra>(cborRaw);
        byte[] serialized = CborSerializer.Serialize(blockWithEra);

        Assert.Equal(Convert.ToHexString(cborRaw), Convert.ToHexString(serialized));
    }

    [Fact]
    public void MaryBlockIsomorphicRoundTrip()
    {
        byte[] cborRaw = LoadTestBlock("mary1.block");

        BlockWithEra blockWithEra = CborSerializer.Deserialize<BlockWithEra>(cborRaw);
        byte[] serialized = CborSerializer.Serialize(blockWithEra);

        Assert.Equal(Convert.ToHexString(cborRaw), Convert.ToHexString(serialized));
    }

    // A transaction envelope in hex: [body, witnesses, ...]. The body is {0: [], 1: [], 2: 0}; `extraBodyEntries` follow the three, counted by `extraCount`.
    private static byte[] TxBytes(string header, string extraBodyEntries, string rest, int extraCount = 0) =>
        Convert.FromHexString(header + (0xA3 + extraCount).ToString("X2", System.Globalization.CultureInfo.InvariantCulture) + "008001800200" + extraBodyEntries + rest);

    private const string Hash28 = "581C11111111111111111111111111111111111111111111111111111111";

    /// <summary>Read(bytes) gives Conway for a four-field envelope with Conway keys.</summary>
    [Fact]
    public void ReadWithoutAnEraGivesConwayForAConwayTransaction()
    {
        byte[] bytes = TxBytes("84", "", "A0F5F6");
        _ = Assert.IsType<PostMaryTransaction>(Transaction.Read(bytes).Value);
    }

    /// <summary>Read(bytes) gives the Dijkstra case for a three-field envelope.</summary>
    [Fact]
    public void ReadWithoutAnEraGivesDijkstraForAThreeFieldEnvelope()
    {
        byte[] bytes = TxBytes("83", "", "A0F6");
        _ = Assert.IsType<DijkstraTransaction>(Transaction.Read(bytes).Value);
    }

    /// <summary>Read(bytes) gives the legacy Dijkstra case for four fields with body key 24 or witness key 8.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadWithoutAnEraGivesDijkstraForFourFieldsWithADijkstraKey(bool bodyKey)
    {
        byte[] bytes = bodyKey ? TxBytes("84", "1818" + "80", "A0F5F6", 1) : TxBytes("84", "", "A10881" + "40" + "F5F6");
        _ = Assert.IsType<DijkstraLegacyTransaction>(Transaction.Read(bytes).Value);
    }

    /// <summary>A guard entry under body key 14 makes a four-field envelope the Dijkstra case; Guards returns it and RequiredSigners is null.</summary>
    [Fact]
    public void ReadWithoutAnEraGivesDijkstraForACredentialGuardUnderKey14()
    {
        byte[] bytes = TxBytes("84", "0E8182" + "00" + Hash28, "A0F5F6", 1);
        DijkstraLegacyTransaction legacy = Assert.IsType<DijkstraLegacyTransaction>(Transaction.Read(bytes).Value);
        Assert.NotNull(legacy.Body.Guards);
        Assert.Null(legacy.Body.RequiredSigners);
    }

    /// <summary>Bare key hashes under body key 14, as a list and as a tag-258 set, are Conway required signers.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadWithoutAnEraGivesConwayForBareKeyHashesUnderKey14(bool set)
    {
        byte[] bytes = TxBytes("84", "0E" + (set ? "D90102" : "") + "81" + Hash28, "A0F5F6", 1);
        PostMaryTransaction conway = Assert.IsType<PostMaryTransaction>(Transaction.Read(bytes).Value);
        Assert.NotNull(conway.Body.RequiredSigners);
    }

    /// <summary>A body key of an earlier era is refused with the hint to pass the era.</summary>
    [Fact]
    public void ReadWithoutAnEraRefusesABodyKeyOfAnEarlierEraWithTheHint()
    {
        byte[] bytes = TxBytes("84", "0680", "A0F5F6", 1);
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => Transaction.Read(bytes));
        Assert.Contains("Transaction.Read(bytes, Era.Mary)", error.Message, StringComparison.Ordinal);
    }
}
