using System.Buffers;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Network.Cbor.BlockFetch;
using SAIB.Cbor.Serialization;
using static Chrysalis.Codec.Extensions.Cardano.Core.AuxiliaryDataExtensions;

namespace Chrysalis.Codec.Test;

public class FreshReencodeTests
{
    private delegate ICborType Decode(ReadOnlyMemory<byte> bytes, out int consumed);
    private const string EncodedTxId = "58200000000000000000000000000000000000000000000000000000000000000000";
    private const string LocalManifest = "x8-local.tsv";
    private const string PallasManifest = "pallas-x8.tsv";
    private const string RefusedPoolIdFixture = "conway8.block";
    private static readonly string[] PreprodFixtureFolders = ["blocks", "transactions"];
    private const string LocalInventory = "3f1479b43ba39c8a847e0966dce1e044d806b37150b493b2870b267ed08fc355";
    private const string PallasInventory = "d30f7cf1d9ddceca33f4731396d34e9f6108880faf301d9c76697c6b057b6250";
    private static readonly JsonSerializerOptions ProjectionOptions = new() { MaxDepth = 256 };

    private static readonly Lazy<Dictionary<string, string[]>> Differences = new(() =>
        Manifest("x8-differences.tsv", 4, 0).ToDictionary(row => row[0], StringComparer.Ordinal));

    private static readonly Lazy<HashSet<string>> Owners = new(() => ManifestLines(LocalManifest)
        .Where(line => line.StartsWith("# owner\t", StringComparison.Ordinal))
        .Select(line => line[8..]).ToHashSet(StringComparer.Ordinal));

    public static IEnumerable<object[]> LocalRows() => ReplayRows(LocalManifest, LocalInventory, 62, 45);

    public static IEnumerable<object[]> PallasRows() => ReplayRows(PallasManifest, PallasInventory, 94, 68);

    private static string[][] ReplayRows(string name, string inventory, int total, int active)
    {
        string[][] rows = Manifest(name, 4, 1);
        ValidateInventory(rows, name, inventory);
        Assert.Equal(total, rows.Length);
        string[][] replay = [.. rows.Where(row => row[3] == "replay").Select(row => row[..3])];
        Assert.Equal(active, replay.Length);
        return replay;
    }

    private static void ValidateInventory(string[][] rows, string name, string inventory)
    {
        foreach (string[] row in rows)
        {
            Assert.True(row[3] == "replay" || Owners.Value.Contains(row[3]) || (name == PallasManifest && row[3] == "local-mirror"),
                $"Unknown disposition '{row[3]}' in {name}: {row[1]}.");
        }
        // Pin file, decoder and source hash, independently of row order and ownership transfers.
        string identities = string.Join('\n', rows.OrderBy(row => row[1], StringComparer.Ordinal)
            .Select(row => string.Join('\t', row[..3])));
        Assert.True(inventory == Sha(System.Text.Encoding.UTF8.GetBytes(identities)), $"Source inventory changed: {name}.");
    }

    [Theory]
    [MemberData(nameof(LocalRows))]
    public void LocalFixture(string digest, string file, string codec)
    {
        ArgumentNullException.ThrowIfNull(file);
        byte[] bytes = Verified(LocalPath(file), digest);
        if (codec == "cli-conway")
        {
            bytes = X10CborListTests.ReadCliWire(bytes);
            codec = nameof(Era.Conway);
        }
        else if (!file.EndsWith(".cbor", StringComparison.Ordinal))
        {
            bytes = Hex(bytes);
        }
        Reencode($"local/{file}", bytes, codec);
    }

    [Theory]
    [Trait("Category", "Integration")]
    [Trait("Corpus", "CodecReencode")]
    [MemberData(nameof(PallasRows))]
    public void PallasFixture(string digest, string file, string codec)
    {
        string? root = Environment.GetEnvironmentVariable("CHRYSALIS_X8_PALLAS");
        Assert.False(string.IsNullOrWhiteSpace(root), "Run TestData/FetchX8Pallas.py and set CHRYSALIS_X8_PALLAS.");
        byte[] wire = Hex(Verified(Path.Combine(root!, file), digest));
        if (file == RefusedPoolIdFixture)
        {
            // X18-CORPUS-POOLID: this Pallas test block carries a stake delegation whose pool key hash is 56 bytes (the same 28 bytes twice).
            // The ledger fixes a pool key hash at 28 bytes; the typed id refuses it when the member is read, where the base returned the bytes unchecked.
            CborValidationException refusal = Assert.Throws<CborValidationException>(() => Reencode($"pallas/{file}", wire, codec));
            Assert.Contains("StakeDelegation.PoolKeyHash", refusal.Message, StringComparison.Ordinal);
            Assert.Contains("expected 28-byte PoolId; actual 56", refusal.Message, StringComparison.Ordinal);
            return;
        }

        Reencode($"pallas/{file}", wire, codec);
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Corpus", "CodecReencode")]
    public void MainnetBlockCorpus()
    {
        string? root = Environment.GetEnvironmentVariable("CHRYSALIS_X8_MAINNET");
        Assert.False(string.IsNullOrWhiteSpace(root), "Set CHRYSALIS_X8_MAINNET to the verified public capture.");
        byte[] index = Verified(Path.Combine(root!, "corpus.json"), "2794807d0226dc2a8cfa69f71ddb55eecc266b893a0e6de57c9177b80e017935");
        byte[] frames = Verified(Path.Combine(root!, "server-to-client.bin"), "01007e6529e417bd252f91031fdf6f81afd8df300e744a8694754c11cf307e44");
        using JsonDocument corpus = JsonDocument.Parse(index);
        Assert.Equal("recorded-frames-v1", corpus.RootElement.GetProperty("format").GetString());
        ArrayBufferWriter<byte> payload = new();
        foreach (JsonElement group in corpus.RootElement.GetProperty("bodies").EnumerateArray())
        {
            foreach (JsonElement frame in group.EnumerateArray())
            {
                const int muxHeaderLength = 8;
                payload.Write(frames.AsSpan(frame.GetProperty("offset").GetInt32() + muxHeaderLength,
                    frame.GetProperty("length").GetInt32() - muxHeaderLength));
            }
        }

        ReadOnlyMemory<byte> messages = payload.WrittenMemory;
        _ = Assert.IsType<StartBatch>(BlockFetchMessage.Read(messages, out int consumed));
        messages = messages[consumed..];
        List<string> errors = [];
        for (int i = 0; i < 1000; i++)
        {
            BlockBody block = Assert.IsType<BlockBody>(BlockFetchMessage.Read(messages, out consumed));
            messages = messages[consumed..];
            string fixture = $"mainnet/{i:D4}";
            try
            {
                _ = Reencode(fixture, block.Body.Value, Read<BlockWithEra>);
            }
            catch (Exception error)
            {
                errors.Add($"{fixture}: {error.Message}");
            }
        }
        _ = Assert.IsType<BatchDone>(BlockFetchMessage.Read(messages, out consumed));
        Assert.Equal(messages.Length, consumed);
        Assert.True(errors.Count == 0, string.Join('\n', errors));
    }

    [Fact]
    public void DifferencePinsNameReplayRows()
    {
        HashSet<string> local = LocalRows().Select(row => $"local/{row[1]}").ToHashSet(StringComparer.Ordinal);
        HashSet<string> pallas = PallasRows().Select(row => $"pallas/{row[1]}").ToHashSet(StringComparer.Ordinal);
        Assert.All(Differences.Value.Keys, fixture => Assert.True(local.Contains(fixture) || pallas.Contains(fixture) ||
            (fixture.StartsWith("mainnet/", StringComparison.Ordinal) && fixture.Length == 12 &&
             int.TryParse(fixture.AsSpan(8), out int slot) && slot is >= 0 and < 1000),
            $"Unknown replay pin: {fixture}"));
    }

    [Fact]
    public void LocalFilesAndPallasMirrorsMatchInventory()
    {
        string[][] local = Manifest(LocalManifest, 4, 1);
        string[][] pallas = Manifest(PallasManifest, 4, 1);
        HashSet<string> names = local.Select(row => row[1]).ToHashSet(StringComparer.Ordinal);
        HashSet<string> hashes = local.Select(row => row[0]).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(15, pallas.Count(row => row[3] == "local-mirror"));
        Assert.All(pallas, row => Assert.Equal(hashes.Contains(row[0]), row[3] == "local-mirror"));

        string data = Path.GetDirectoryName(LocalPath(LocalManifest))!;
        IEnumerable<string> inTree = Directory.EnumerateFiles(data)
            .Where(path => Path.GetExtension(path) is ".block" or ".header" or ".tx").Select(path => Path.GetFileName(path));
        IEnumerable<string> vendored = Directory.EnumerateFiles(Path.Combine(data, "X8Sources"), "*.cbor", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(data, path).Replace(Path.DirectorySeparatorChar, '/'));
        IEnumerable<string> preprod = PreprodFixtureFolders.SelectMany(folder =>
            Directory.EnumerateFiles(LocalPath($"g1/{folder}"), "*.cbor").Select(path => $"g1/{folder}/{Path.GetFileName(path)}"));
        Assert.All(inTree.Concat(vendored).Concat(preprod), file => Assert.Contains(file, names));
        foreach (string[] row in local.Where(row => row[3] != "replay" && !UnvendoredByron(row[1])))
        {
            _ = Verified(LocalPath(row[1]), row[0]);
        }
    }

    private static bool UnvendoredByron(string file) => file is
        "X8Sources/consensus/disk-Byron_EBB.cbor" or "X8Sources/consensus/disk-Byron_regular.cbor" or
        "X8Sources/consensus/n2n-Byron_EBB.cbor" or "X8Sources/consensus/n2n-Byron_regular.cbor";

    [Theory]
    [InlineData(true, "Unknown disposition")]
    [InlineData(false, "Source inventory changed")]
    public void InventoryCannotSilentlyDropStrictRows(bool misspell, string error)
    {
        string[][] rows = Manifest(LocalManifest, 4, 1);
        string[] strict = Assert.Single(rows, row => row[1] == "allegra1.block");
        Assert.Equal("replay", strict[3]);
        if (misspell)
        {
            strict[3] = "repl ay";
        }
        else
        {
            rows = [.. rows.Where(row => row != strict)];
        }
        Exception failure = Assert.Throws<Xunit.Sdk.TrueException>(() => ValidateInventory(rows, LocalManifest, LocalInventory));
        Assert.Contains(error, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("A200010203", "A202030001", "map-order")]
    [InlineData("BF00010203FF", "A200010203", "map-framing")]
    [InlineData("9F0102FF", "820102", "array-framing")]
    [InlineData("A200010002", "A200020001", null)] // duplicate key values exchanged
    [InlineData("A200010203", "A202010003", null)] // values assigned to the wrong keys
    [InlineData("A10001", "A10002", null)] // leaf changed
    [InlineData("D901028101", "8101", null)] // tag lost
    [InlineData("A2810001810102", "A2810102810001", null)] // composite keys do not move
    [InlineData("820102", "98020102", null)] // definite array header widened
    [InlineData("9F0102FF", "98020102", null)] // definite side must use preferred width
    [InlineData("5F5801AAFF", "5F41AAFF", "argument-width")]
    [InlineData("5F41AAFF", "5F5801AAFF", null)] // fresh chunk widened
    [InlineData("5F5801AAFF", "5F41BBFF", null)] // chunk payload changed
    [InlineData("5801AA", "41AA", null)] // not a chunk
    public void ClassifierProvesOnlyKnownWireDifferences(string original, string fresh, string? expected)
    {
        string classes = X8WireDifferences.Classify(Convert.FromHexString(original), Convert.FromHexString(fresh));
        if (expected is null)
        {
            Assert.StartsWith("unexplained", classes, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(expected, classes);
        }
    }

    // Conway CDDL at 95b369053fd32422695a81fb7d5289d6dd35eee2:
    // multiasset<a> permits zero outer pairs; transaction_id is hash32;
    // vkeywitnesses use a nonempty list (optionally tagged), not a deduplicating collection.
    [Fact]
    public void ConwayAcceptsEmptyOuterMultiAsset()
    {
        byte[] bytes = [0x82, 0x01, 0xA0];
        LovelaceWithMultiAsset amount = LovelaceWithMultiAsset.Read(bytes);
        Assert.Equal(1UL, amount.Amount);
        Assert.Empty(amount.MultiAsset.Value);
        _ = Reencode("Conway empty multiasset", bytes, Read<LovelaceWithMultiAsset>);
    }

    [Fact]
    public void ConwayAccepts32ByteTransactionId()
    {
        byte[] bytes = [0x82, 0x58, 32, .. new byte[32], 0x00];
        TxId id = CborSerializer.Deserialize<TransactionInput>(bytes).TransactionId;
        Assert.Equal(32, id.AsSpan().Length);
        Assert.True(id.AsSpan().SequenceEqual(bytes.AsSpan(3, 32)));
        _ = Reencode("Conway 32-byte transaction id", bytes, Read<TransactionInput>);
    }

    [Theory]
    [InlineData(31)]
    [InlineData(33)]
    public void ConwayTransactionIdHasExactly32Bytes(int length)
    {
        byte[] id = new byte[length];
        byte[] input = [0x82, 0x58, (byte)length, .. id, 0x00];
        byte[] body = [0xA3, 0x00, 0x81, .. input, 0x01, 0x80, 0x02, 0x00];
        CborList<TransactionInput> inputs = ConwayTransactionBody.Read(body).Inputs;
        Assert.Equal(1, inputs.Count);
        Assert.Multiple(
            () => AssertWrongTransactionId(() => TransactionInput.Read(input)),
            () => AssertWrongTransactionId(() => CborSerializer.Deserialize<TransactionInput>(input)),
            () => AssertWrongTransactionId(() => Assert.Equal(input, inputs.First().Raw.ToArray())),
            () => _ = Assert.Throws<ArgumentException>(() => _ = new TxId(id)));
    }

    [Theory]
    [InlineData("80")]
    [InlineData("81" + EncodedTxId)]
    [InlineData("83" + EncodedTxId + "0000")]
    public void TransactionInputWrongFieldCountFailsAtArrayHead(string hex)
    {
        byte[] input = Convert.FromHexString(hex);
        Assert.Equal(0, Assert.Throws<CborDecodeException>(() => TransactionInput.Read(input)).Offset);
        Assert.Equal(0, Assert.Throws<CborDecodeException>(() => CborSerializer.Deserialize<TransactionInput>(input)).Offset);
    }

    [Fact]
    public void ConwayChunkedTransactionIdChecksLogicalLength()
    {
        byte[] prefix = [0x82, 0x5F, 0x50, .. new byte[16], 0x50, .. new byte[16]];
        byte[] valid = [.. prefix, 0xFF, 0x00];
        byte[] invalid = [.. prefix, 0x41, 0x00, 0xFF, 0x00];
        Assert.Equal(32, TransactionInput.Read(valid).TransactionId.AsSpan().Length);
        AssertWrongTransactionId(() => TransactionInput.Read(invalid));
    }

    private static void AssertWrongTransactionId(Action read)
    {
        CborValidationException error = Assert.Throws<CborValidationException>(read);
        Assert.Contains(nameof(TransactionInput.TransactionId), error.TypePath, StringComparison.Ordinal);
        Assert.Contains("32", error.Expected, StringComparison.Ordinal);
    }

    [Fact]
    public void ConwayPreservesRepeatedWitnesses()
    {
        byte[] witness = [0x82, 0x58, 0x20, .. new byte[32], 0x58, 0x40, .. new byte[64]];
        byte[] bytes = [0xA1, 0x00, 0xD9, 0x01, 0x02, 0x82, .. witness, .. witness];
        PostAlonzoTransactionWitnessSet witnesses = PostAlonzoTransactionWitnessSet.Read(bytes);
        Assert.Collection(witnesses.VKeyWitnesses!.Value,
            entry => Assert.Equal(witness, entry.Raw.ToArray()),
            entry => Assert.Equal(witness, entry.Raw.ToArray()));
        PostMaryTransaction transaction = Assert.IsType<PostMaryTransaction>(Transaction.Read(TransactionWithWitnesses(bytes), Era.Conway).Value);
        Assert.Equal(bytes, transaction.Witnesses.Raw.ToArray());
        _ = Reencode("Conway repeated witnesses", bytes, Read<PostAlonzoTransactionWitnessSet>);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    [InlineData(7, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    [InlineData(6, true)]
    [InlineData(7, true)]
    public void ConwayRejectsPresentEmptyWitnessList(int key, bool tagged)
    {
        byte[] witness = tagged ? [0xA1, (byte)key, 0xD9, 0x01, 0x02, 0x80] : [0xA1, (byte)key, 0x80];
        AssertEmptyConwayWitnessRejected(witness);
    }

    [Theory]
    [InlineData("A105A0")]
    [InlineData("A105BFFF")]
    [InlineData("A1009FFF")]
    [InlineData("A100D901029FFF")]
    public void ConwayRejectsOtherPresentEmptyWitnessCollections(string hex) =>
        AssertEmptyConwayWitnessRejected(Convert.FromHexString(hex));

    [Fact]
    public void ConwayChecksAllWitnessMapsOnRequestButNotOnHeaderRead()
    {
        ConwayBlock fixture = ConwayBlock.Read(Hex(File.ReadAllBytes(LocalPath("conway.block"))));
        byte[] block = [0x85, .. fixture.Header.Raw.Span, 0x80, 0x82, 0xA0, 0xA1, 0x00, 0x80, 0xA0, 0x80];
        ConwayBlock conway = ConwayBlock.Read(block);
        Assert.Equal(fixture.Header.Raw.ToArray(), conway.Header.Raw.ToArray());
        Assert.Equal(2, BabbageBlock.Read(block).TransactionWitnessSets.Count);
        _ = Assert.ThrowsAny<CborDecodeException>(() => conway.TransactionWitnessSets);
    }

    [Fact]
    public void ConwayWrongWitnessMapReportsItsOwnPositionAndKind()
    {
        byte[] scalar = [0x42, 0x11, 0x22];
        byte[] block = [0x85, 0x80, 0x80, 0x82, 0xA0, .. scalar, 0xA0, 0x80];
        CborDecodeException later = Assert.Throws<CborDecodeException>(() => ConwayBlock.Read(block).TransactionWitnessSets);
        Assert.Equal(6, later.Offset); // SAIB's cursor is just past the wrong item's head at byte 5.
        Assert.Equal("byte string", later.Actual);
        CborDecodeException direct = Assert.Throws<CborDecodeException>(() => Transaction.Read(TransactionWithWitnesses(scalar), Era.Conway));
        Assert.Equal(3, direct.Offset); // The same item starts at byte 2 of the transaction.
        Assert.Equal("byte string", direct.Actual);
    }

    [Fact]
    public void ConwayAllowsAbsentWitnessKeysAndBabbageAllowsAnEmptyWitnessList()
    {
        _ = Transaction.Read(TransactionWithWitnesses([0xA0]), Era.Conway);
        _ = Transaction.Read(TransactionWithWitnesses([0xA1, 0x00, 0x80]), Era.Babbage);
    }

    private static byte[] TransactionWithWitnesses(ReadOnlySpan<byte> witness) => [0x84, 0xA0, .. witness, 0xF5, 0xF6];

    private static void AssertEmptyConwayWitnessRejected(ReadOnlySpan<byte> witness)
    {
        byte[] transaction = TransactionWithWitnesses(witness);
        CborDecodeException error = Assert.ThrowsAny<CborDecodeException>(() => Transaction.Read(transaction, Era.Conway));
        Assert.Contains("nonempty", error.Expected, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("alonzo9.block", 0)]
    [InlineData("alonzo14.block", 2)]
    public void HistoricalPlutusConstructorSlotKeepsOriginalAndChoosesFreshTag(string file, int witnessIndex)
    {
        string? root = Environment.GetEnvironmentVariable("CHRYSALIS_X8_PALLAS");
        Assert.False(string.IsNullOrWhiteSpace(root), "Run TestData/FetchX8Pallas.py and set CHRYSALIS_X8_PALLAS.");
        string digest = Assert.Single(Manifest(PallasManifest, 4, 1), row => row[1] == file)[0];
        byte[] wire = Hex(Verified(Path.Combine(root!, file), digest));
        BlockWithEra block = BlockWithEra.Read(wire);
        AlonzoCompatibleBlock alonzo = Assert.IsType<AlonzoCompatibleBlock>(block.Block.Value);
        PlutusConstr original = Assert.IsType<PlutusConstr>(alonzo.TransactionWitnessSets.ElementAt(witnessIndex).PlutusDataSet!.Value.First().Value);
        Assert.StartsWith("D8668200", Convert.ToHexString(original.Raw.Span), StringComparison.Ordinal);
        Assert.Equal(original.Raw.ToArray(), CborSerializer.Serialize(original));
        Assert.Equal(wire, CborSerializer.Serialize(block));
        PlutusConstr fresh = PlutusConstr.Create(ConstructorAlternative(original), original.Fields);
        Assert.StartsWith("D879", Convert.ToHexString(fresh.Raw.Span), StringComparison.Ordinal);
        Assert.Equal(ConstructorAlternative(original), ConstructorAlternative(fresh));
        Assert.Equal(original.Fields.Raw.ToArray(), fresh.Fields.Raw.ToArray());
    }

    [Fact]
    public void RelayKeepsIpv4OctetsInWireOrder()
    {
        // Pallas daecef59:test_data/alonzo2.block, single_host_addr in a pool registration.
        byte[] wire = Convert.FromHexString("84001917704447F4A4CDF6");
        SingleHostAddr relay = CborSerializer.Deserialize<SingleHostAddr>(wire, out int consumed);
        Assert.Equal(wire.Length, consumed);
        byte[] address = [0x47, 0xF4, 0xA4, 0xCD];
        Assert.Equal(address, relay.Ipv4!.Value.ToArray());
        Assert.Equal(wire, SingleHostAddr.Create(relay.Tag, relay.Port, relay.Ipv4, relay.Ipv6).Raw.ToArray());
    }

    [Fact]
    public void CreateWritesNullInEveryNullableLedgerSlot()
    {
        string h28 = new('0', 56), h32 = new('0', 64);
        RewardAccount account = new((byte[])[0xE0, .. new byte[28]]);
        Credential credential = Credential.Create(0, new Hash28(new byte[28]));
        Anchor anchor = Anchor.Create("https://example.invalid", new Hash32(new byte[32]));
        ShelleyTransaction shelley = ShelleyTransaction.Read(Verified(LocalPath("X8Sources/ledger/shelley.cbor"), "43d296c8a155d61b97782dd07168e62b00e4e0bdc30fd150edd066d4153f6392"));
        AllegraTransaction allegra = AllegraTransaction.Read(Verified(LocalPath("X8Sources/ledger/allegra.cbor"), "f99dddb6fff761878a9b275e696f60c30ad830abd38c91a842dfdfd1e3167980"));
        (string Expected, ICborType Value)[] rows =
        [
            ("8A03581C" + h28 + "5820" + h32 + "0000D81E820001581DE0" + h28 + "8080F6", PoolRegistration.Create(3, new PoolId(new byte[28]), new Hash32(new byte[32]), 0, 0, new CborRationalNumber(0, 1), account, CborList.Create<KeyHash>([]), CborList.Create<Relay>([]), null)),
            ("830F8200581C" + h28 + "F6", ResignCommitteeColdCert.Create(15, credential, null)),
            ("8400F6F6F6", SingleHostAddr.Create(0, null, null, null)),
            ("8301F663646E73", SingleHostName.Create(1, "dns", null)),
            ("8400F6A0F6", ParameterChangeAction.Create(0, ProtocolParamUpdate.Read((byte[])[0xA0]), null, null)),
            ("8301F6820A00", HardForkInitiationAction.Create(1, ProtocolVersion.Create(10, 0), null)),
            ("8302A0F6", TreasuryWithdrawalsAction.Create(2, [], null)),
            ("8203F6", NoConfidence.Create(3, null)),
            ("8504F680A0D81E820001", UpdateCommittee.Create(4, CborList.Create<Credential>([]), new MemberTermLimits([]), new CborRationalNumber(0, 1), null)),
            ("8305F682827768747470733A2F2F6578616D706C652E696E76616C69645820" + h32 + "F6", NewConstitution.Create(5, Constitution.Create(anchor, null), null)),
            ("8201F6", VotingProcedure.Create(1, null)),
            ("83" + Convert.ToHexString(shelley.Body.Raw.Span) + Convert.ToHexString(shelley.Witnesses.Raw.Span) + "F6", ShelleyTransaction.Create(shelley.Body, shelley.Witnesses, null)),
            ("83" + Convert.ToHexString(allegra.Body.Raw.Span) + Convert.ToHexString(allegra.Witnesses.Raw.Span) + "F6", AllegraTransaction.Create(allegra.Body, allegra.Witnesses, null))
        ];
        Assert.All(rows, row => Assert.Equal(row.Expected, Convert.ToHexString(row.Value.Raw.Span)));
    }

    private static string[] ManifestLines(string name) =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "TestData", name));

    private static string[][] Manifest(string name, int columns, int key)
    {
        string[][] rows = [.. ManifestLines(name).Where(line => !line.StartsWith('#', StringComparison.Ordinal)).Select(line => line.Split('\t'))];
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.Equal(columns, row.Length));
        Assert.Equal(rows.Length, rows.Select(row => row[key]).Distinct(StringComparer.Ordinal).Count());
        return rows;
    }

    private static string LocalPath(string file)
    {
        string root = RepositoryRoot();
        if (file.StartsWith("dj/", StringComparison.Ordinal))
        {
            return Path.Combine(root, "src", "Chrysalis.IntegrationTests", "Golden", "Dijkstra", file[3..]);
        }
        return file.StartsWith("g1/", StringComparison.Ordinal)
            ? Path.Combine(root, "src", "Chrysalis.Network.Tests", "Fixtures", "Preprod", file[3..])
            : Path.Combine(root, "src", "Chrysalis.Codec.Test", "TestData", file);
    }

    internal static string RepositoryRoot()
    {
        for (DirectoryInfo? path = new(AppContext.BaseDirectory); path is not null; path = path.Parent)
        {
            if (File.Exists(Path.Combine(path.FullName, "Chrysalis.slnx")))
            {
                return path.FullName;
            }
        }
        throw new DirectoryNotFoundException("Cannot locate Chrysalis fixture sources from the test assembly.");
    }

    internal static byte[] Verified(string path, string digest)
    {
        byte[] bytes = File.ReadAllBytes(path);
        Assert.True(digest == Sha(bytes), $"SHA-256 mismatch: {Path.GetFileName(path)}");
        return bytes;
    }

    private static byte[] Hex(byte[] bytes) => Convert.FromHexString(System.Text.Encoding.UTF8.GetString(bytes).Trim());

    internal static string Sha(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void Reencode(string fixture, ReadOnlyMemory<byte> bytes, string codec)
    {
        if (codec == "block-n2n")
        {
            CborReader reader = new(bytes.Span);
            Assert.True(reader.TryReadSemanticTag(out ulong tag));
            Assert.Equal(24UL, tag);
            byte[] body = reader.ReadByteStringToArray();
            Assert.True(reader.Buffer.IsEmpty);
            // Pins explain just the independently rebuilt payload. Require the original outer framing
            // to be exactly what the tag-24 envelope writer emits, for the original payload length.
            Assert.True(bytes.Span.SequenceEqual(TaggedBlock(body).WrittenSpan), $"Tag-24 block framing differs: {fixture}");
            ReadOnlyMemory<byte> fresh = Reencode(fixture, body, Read<BlockWithEra>);
            CborReader envelope = new(TaggedBlock(fresh).WrittenSpan);
            Assert.True(envelope.TryReadSemanticTag(out tag));
            Assert.Equal(24UL, tag);
            Assert.True(fresh.Span.SequenceEqual(envelope.ReadByteStringToArray()));
            Assert.True(envelope.Buffer.IsEmpty);
            return;
        }
        Decode read = codec switch
        {
            "block" => Read<BlockWithEra>,
            "block-alonzo" => Read<AlonzoCompatibleBlock>,
            "block-babbage" => Read<BabbageBlock>,
            "block-conway" => Read<ConwayBlock>,
            "pallas-legacy-tx" => (raw, out consumed) => Transaction.Read(raw, Era.Alonzo, out consumed),
            "Byron" => Read<ByronTxPayload>,
            "byron-header" => Read<ByronBlockHead>,
            "header" => Read<BlockHeader>,
            _ when Enum.TryParse(codec, out Era era) => (raw, out consumed) => Transaction.Read(raw, era, out consumed),
            _ => throw new InvalidOperationException($"Unknown fixture decoder: {codec}")
        };
        _ = Reencode(fixture, bytes, read);
    }

    private static ArrayBufferWriter<byte> TaggedBlock(ReadOnlyMemory<byte> body)
    {
        ArrayBufferWriter<byte> output = new();
        CborWriter writer = new(output);
        writer.WriteSemanticTag(24);
        writer.WriteByteString(body.Span);
        return output;
    }

    private static ICborType Read<T>(ReadOnlyMemory<byte> bytes, out int consumed) where T : ICborType =>
        CborSerializer.Deserialize<T>(bytes, out consumed);

    private static Type CaseType(ICborType value) =>
        value is IUnion { Value: { } @case } ? @case.GetType() : value.GetType();

    private static ReadOnlyMemory<byte> Reencode(string fixture, ReadOnlyMemory<byte> bytes, Decode read)
    {
        ICborType decoded = read(bytes, out int consumed);
        Assert.Equal(bytes.Length, consumed);
        Assert.True(bytes.Span.SequenceEqual(decoded.Raw.Span), $"Preserved bytes differ: {fixture}");
        ICborType rebuilt = Assert.IsAssignableFrom<ICborType>(Rebuild(decoded));
        Assert.False(rebuilt.Raw.IsEmpty);
        ICborType reread = read(rebuilt.Raw, out consumed);
        Assert.Equal(rebuilt.Raw.Length, consumed);
        Assert.Equal(CaseType(decoded), CaseType(reread));
        JsonElement before = JsonSerializer.SerializeToElement(Value(decoded), ProjectionOptions);
        JsonElement after = JsonSerializer.SerializeToElement(Value(reread), ProjectionOptions);
        Assert.True(JsonElement.DeepEquals(before, after), $"{fixture}: fresh bytes decode to a different value.");
        bool identical = bytes.Span.SequenceEqual(rebuilt.Raw.Span);
        if (Differences.Value.TryGetValue(fixture, out string[]? pin))
        {
            string classes = X8WireDifferences.Classify(bytes, rebuilt.Raw);
            Assert.False(identical || classes.Length == 0 || classes.StartsWith("unexplained", StringComparison.Ordinal), $"{fixture}: obsolete or unexplained pin ({classes}).");
            Assert.Equal(pin[1], Sha(bytes.Span));
            Assert.Equal(pin[2], Sha(rebuilt.Raw.Span));
            Assert.Equal(pin[3], classes);
        }
        else
        {
            Assert.True(identical, $"{fixture}: unpinned fresh encoding ({Sha(bytes.Span)}/{Sha(rebuilt.Raw.Span)}).");
        }
        return rebuilt.Raw;
    }

    private static PropertyInfo? FactoryProperty(Type type, string name)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase;
        return type.GetProperty(name, flags) ?? (name.EndsWith("Value", StringComparison.Ordinal) ? type.GetProperty(name[..^5], flags) : null);
    }

    private static MethodInfo Factory(Type type)
    {
        MethodInfo[] candidates = [.. type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(method => method.Name == "Create" && method.ReturnType == type && method.GetParameters().All(parameter =>
                parameter.Name == "constrIndex" || FactoryProperty(type, parameter.Name!)?.PropertyType == parameter.ParameterType))];
        Assert.True(candidates.Length == 1, $"No unique matching Create for {type.FullName}: {candidates.Length}.");
        return candidates[0];
    }

    private static object? Field(ICborType value, ParameterInfo parameter) => parameter.Name == "constrIndex"
        ? ConstructorAlternative(value)
        : FactoryProperty(value.GetType(), parameter.Name!)!.GetValue(value);

    private static int ConstructorAlternative(ICborType value)
    {
        if (value is not PlutusConstr)
        {
            return value.ConstrIndex;
        }
        CborReader reader = new(value.Raw.Span);
        Assert.True(reader.TryReadSemanticTag(out ulong tag));
        // Compact forms expose the wire tag; tag 102 exposes the logical alternative.
        return tag switch
        {
            102 => value.ConstrIndex,
            >= 121 and <= 127 => (int)tag - 121,
            >= 1280 and <= 1400 => (int)tag - 1280 + 7,
            _ => throw new InvalidOperationException($"Unsupported Plutus constructor tag {tag}.")
        };
    }

    private static object? Value(object? value) => value switch
    {
        CborEncodedValue encoded => Convert.ToHexString(encoded.Value.Span),
        CborAny opaque => Convert.ToHexString(opaque.Raw.Span),
        ICborType list when IsCborList(list.GetType()) => new
        {
            cbor = list.GetType().FullName,
            list.IsIndefinite,
            HasSetTag = (bool)list.GetType().GetProperty(nameof(CborList<>.HasSetTag))!.GetValue(list)!,
            items = ((IEnumerable)list).Cast<object?>().Select(Value).ToArray()
        },
        ICborType map when IsCborMap(map.GetType()) => ((IEnumerable)map).Cast<object>()
            .Select(entry => new
            {
                key = Value(entry.GetType().GetProperty("Key")!.GetValue(entry)),
                value = Value(entry.GetType().GetProperty("Value")!.GetValue(entry))
            })
            .OrderBy(entry => JsonSerializer.Serialize(entry.key, ProjectionOptions), StringComparer.Ordinal).ToArray(),
        IUnion union => Value(union.Value),
        ICborType cbor => new { cbor = cbor.GetType().FullName, fields = Factory(cbor.GetType()).GetParameters().ToDictionary(parameter => parameter.Name!, parameter => Value(Field(cbor, parameter)), StringComparer.Ordinal) },
        ReadOnlyMemory<byte> memory => Convert.ToHexString(memory.Span),
        byte[] bytes => Convert.ToHexString(bytes),
        not null when value.GetType().IsDefined(typeof(CborHashAttribute), inherit: false) => value.ToString(),
        IDictionary map => map.Keys.Cast<object>().Select(key => new { key = Value(key), value = Value(map[key]) })
            .OrderBy(entry => JsonSerializer.Serialize(entry.key, ProjectionOptions), StringComparer.Ordinal).ToArray(),
        IList list => list.Cast<object?>().Select(Value).ToArray(),
        not null when IsPair(value.GetType()) => new { key = Value(value.GetType().GetProperty("Key")!.GetValue(value)), value = Value(value.GetType().GetProperty("Value")!.GetValue(value)) },
        _ => value
    };

    private static bool IsCborList(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(CborList<>);

    private static CborList<T> RebuildCborList<T>(CborList<T> list)
    {
        T[] items = new T[list.Count];
        int index = 0;
        foreach (T item in list)
        {
            items[index++] = (T)Rebuild(item)!;
        }
        return CborList.Create(items, list.IsIndefinite, list.HasSetTag);
    }

    private static bool IsCborMap(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(CborMap<,>);

    private static CborMap<TKey, TValue> RebuildCborMap<TKey, TValue>(CborMap<TKey, TValue> map) where TKey : notnull
    {
        KeyValuePair<TKey, TValue>[] entries = new KeyValuePair<TKey, TValue>[map.Count];
        int index = 0;
        foreach ((TKey key, TValue val) in map)
        {
            entries[index++] = new((TKey)Rebuild(key)!, (TValue)Rebuild(val)!);
        }
        return CborMap<TKey, TValue>.Create(entries, isIndefinite: false);
    }

    private static bool IsPair(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>);

    // Rebuild bottom-up. Create takes materialized children, not the original preserved bytes.
    private static object? Rebuild(object? value)
    {
        if (value is null)
        {
            return null;
        }
        if (value is byte[] bytes)
        {
            return bytes;
        }
        if (value is CborEncodedValue encoded)
        {
            // The enclosing writer writes tag 24 and the byte-string framing from the payload.
            return new CborEncodedValue(encoded.Value);
        }
        if (value is CborAny opaque)
        {
            // The entire wire item, rather than a decoded property, is the value of CborAny.
            return CborAny.FromRaw(opaque.Raw);
        }
        Type type = value.GetType();
        if (value is ICborType cbor)
        {
            try
            {
                if (IsCborList(type))
                {
                    return typeof(FreshReencodeTests).GetMethod(nameof(RebuildCborList), BindingFlags.Static | BindingFlags.NonPublic)!
                        .MakeGenericMethod(type.GetGenericArguments()[0]).Invoke(null, [value]);
                }
                if (IsCborMap(type))
                {
                    return typeof(FreshReencodeTests).GetMethod(nameof(RebuildCborMap), BindingFlags.Static | BindingFlags.NonPublic)!
                        .MakeGenericMethod(type.GetGenericArguments()).Invoke(null, [value]);
                }
                if (value is IUnion union)
                {
                    if (union.Value is null)
                    {
                        return Activator.CreateInstance(type)!;
                    }
                    object inner = Rebuild(union.Value)!;
                    ConstructorInfo ctor = type.GetConstructor([inner.GetType()])
                        ?? throw new InvalidOperationException($"Missing union constructor on {type.FullName}({inner.GetType().FullName}).");
                    return ctor.Invoke([inner]);
                }
                // Create has no argument for key 5 of auxiliary data, so a map that carries it stays as read, as opaque bytes do.
                if (value is PostAlonzoAuxiliaryDataMap auxiliary && ((AuxiliaryData)auxiliary).PlutusV4ScriptSet() is not null)
                {
                    return value;
                }

                MethodInfo create = Factory(type);

                object?[] arguments = [.. create.GetParameters().Select(parameter => Rebuild(Field(cbor, parameter)))];
                return create.Invoke(null, arguments);
            }
            catch (TargetInvocationException error) when (error.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                throw;
            }
        }
        if (value is IDictionary map)
        {
            IDictionary rebuilt = (IDictionary)Activator.CreateInstance(type)!;
            foreach (DictionaryEntry entry in map)
            {
                rebuilt.Add(Rebuild(entry.Key)!, Rebuild(entry.Value));
            }
            return rebuilt;
        }
        if (value is IList list)
        {
            IList rebuilt = (IList)Activator.CreateInstance(type)!;
            foreach (object? item in list)
            {
                _ = rebuilt.Add(Rebuild(item));
            }
            return rebuilt;
        }
        if (IsPair(type))
        {
            return Activator.CreateInstance(type, Rebuild(type.GetProperty("Key")!.GetValue(value)),
                Rebuild(type.GetProperty("Value")!.GetValue(value)));
        }
        return value;
    }
}
