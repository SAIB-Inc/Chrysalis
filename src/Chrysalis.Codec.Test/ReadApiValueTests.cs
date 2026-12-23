using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Test;

// Read API, values. These tests reach the facade only through Facade, one line per accessor; the expected values come from the case members
// and from TestData/OutsideHashes.tsv.
internal static partial class Facade
{
    internal static ulong Slot(Block block) => block.Slot;

    internal static ulong Height(Block block) => block.Height;

    internal static Era? EraOf(Block block) => block.Era;

    internal static Era PreciseEra(BlockWithEra block) => block.Era;

    internal static BlockHeader Header(Block block) => block.Header;

    internal static TransactionBodyList TransactionBodies(Block block) => block.TransactionBodies;

    internal static TransactionWitnessSetList TransactionWitnessSets(Block block) => block.TransactionWitnessSets;

    internal static TransactionInputList Inputs(TransactionBody body) => body.Inputs;

    internal static TransactionOutputList Outputs(TransactionBody body) => body.Outputs;

    internal static ulong Fee(TransactionBody body) => body.Fee;

    internal static string BlockHashText(Block block) => block.Hash.ToString();

    internal static string HeaderHashText(BlockHeader header) => header.Hash.ToString();

    // The hash of a body is a TxId, whose text is lower case.
    internal static string BodyHashText(TransactionBody body) => body.Hash.ToString();

    internal static bool HasRedeemers(TransactionWitnessSet set) => set.Redeemers is not null;

    internal static VrfCert VrfResult(BlockHeaderBody body) => body.VrfResult;

    internal static OperationalCert OperationalCertOf(BlockHeaderBody body) => body.OperationalCert;

    internal static ProtocolVersion ProtocolVersionOf(BlockHeaderBody body) => body.ProtocolVersion;
}

internal static class ReadApiFixtures
{
    internal static readonly string[] KindNames = ["block", "header", "body"];

    internal static readonly string[] InventoryFiles =
    [
        "genesis.block", "byron1.block", "byron2.block", "byron3.block", "byron4.block", "byron5.block", "byron6.block", "byron7.block", "byron8.block"
    ];

    internal static byte[] FixtureBytes(string fixture)
    {
        string path = Path.Combine(FreshReencodeTests.RepositoryRoot(), fixture.Replace('/', Path.DirectorySeparatorChar));
        return fixture.EndsWith(".block", StringComparison.Ordinal) ? Convert.FromHexString(File.ReadAllText(path).Trim()) : File.ReadAllBytes(path);
    }

    internal static string TestData(string file) =>
        Path.Combine(FreshReencodeTests.RepositoryRoot(), "src", "Chrysalis.Codec.Test", "TestData", file);

    internal static byte[] LoadTestBlock(string file) => Convert.FromHexString(File.ReadAllText(TestData(file)).Trim());

    // The era envelope files (a tag 0 to 7 pair) read as BlockWithEra; alonzo, babbage and conway are bare blocks.
    internal static Block Load(string file, out BlockWithEra? envelope)
    {
        byte[] bytes = LoadTestBlock(file);
        switch (file)
        {
            case "alonzo.block":
                envelope = null;
                return AlonzoCompatibleBlock.Read(bytes);
            case "babbage.block":
                envelope = null;
                return BabbageBlock.Read(bytes);
            case "conway.block":
                envelope = null;
                return ConwayBlock.Read(bytes);
            default:
                BlockWithEra era = CborSerializer.Deserialize<BlockWithEra>(bytes);
                envelope = era;
                return era.Block;
        }
    }

    internal static Block Load(string file) => Load(file, out _);

    internal static string Hex(ReadOnlyMemory<byte> bytes) => Convert.ToHexString(bytes.Span);

    // The expected values below come from the case members, not from the facade.
    internal static List<TransactionBody> CaseBodies(Block block) => block.Value switch
    {
        ByronMainBlock byron => [.. byron.Body.TxPayload.Select(static payload => (TransactionBody)payload.Transaction)],
        ByronEbBlock => [],
        AlonzoCompatibleBlock alonzo => [.. alonzo.TransactionBodies.Select(static body => (TransactionBody)body)],
        BabbageBlock babbage => [.. babbage.TransactionBodies.Select(static body => (TransactionBody)body)],
        ConwayBlock conway => [.. conway.TransactionBodies.Select(static body => (TransactionBody)body)],
        _ => throw new InvalidOperationException("A block with no case.")
    };

    internal static List<TransactionWitnessSet> CaseWitnessSets(Block block) => block.Value switch
    {
        AlonzoCompatibleBlock alonzo => [.. alonzo.TransactionWitnessSets.Select(static set => (TransactionWitnessSet)set)],
        BabbageBlock babbage => [.. babbage.TransactionWitnessSets.Select(static set => (TransactionWitnessSet)set)],
        ConwayBlock conway => [.. conway.TransactionWitnessSets.Select(static set => (TransactionWitnessSet)set)],
        ByronMainBlock or ByronEbBlock => [],
        _ => throw new InvalidOperationException("A block with no case.")
    };

    internal static List<TransactionInput> CaseInputs(TransactionBody body) => body.Value switch
    {
        ByronTx byron => [.. byron.Inputs.Where(static input => input.Variant == 0).Select(static input => TransactionInput.Read(input.Data.Value))],
        AlonzoTransactionBody alonzo => [.. alonzo.Inputs],
        BabbageTransactionBody babbage => [.. babbage.Inputs],
        ConwayTransactionBody conway => [.. conway.Inputs],
        _ => throw new InvalidOperationException("A body with no case.")
    };

    internal static List<TransactionOutput> CaseOutputs(TransactionBody body) => body.Value switch
    {
        ByronTx byron => [.. byron.Outputs.Select(static output => (TransactionOutput)output)],
        AlonzoTransactionBody alonzo => [.. alonzo.Outputs],
        BabbageTransactionBody babbage => [.. babbage.Outputs],
        ConwayTransactionBody conway => [.. conway.Outputs],
        _ => throw new InvalidOperationException("A body with no case.")
    };

    internal static ulong CaseFee(TransactionBody body) => body.Value switch
    {
        ByronTx => 0,
        AlonzoTransactionBody alonzo => alonzo.Fee,
        BabbageTransactionBody babbage => babbage.Fee,
        ConwayTransactionBody conway => conway.Fee,
        _ => throw new InvalidOperationException("A body with no case.")
    };

    internal static BlockHeader CaseHeader(Block block) => block.Value switch
    {
        AlonzoCompatibleBlock alonzo => alonzo.Header,
        BabbageBlock babbage => babbage.Header,
        ConwayBlock conway => conway.Header,
        _ => throw new InvalidOperationException("A Byron block has no header.")
    };

    internal static ulong CaseSlot(Block block) => block.Value switch
    {
        ByronMainBlock byron => (byron.Header.ConsensusData.SlotId.Epoch * 21600) + byron.Header.ConsensusData.SlotId.Slot,
        ByronEbBlock ebb => ebb.Header.ConsensusData.Epoch * 21600,
        _ => CaseHeader(block).HeaderBody.Value switch
        {
            AlonzoHeaderBody alonzo => alonzo.Slot,
            BabbageHeaderBody babbage => babbage.Slot,
            _ => throw new InvalidOperationException("A header body with no case.")
        }
    };

    internal static ulong CaseHeight(Block block) => block.Value switch
    {
        ByronMainBlock byron => byron.Header.ConsensusData.Difficulty.FirstOrDefault(),
        ByronEbBlock => 0,
        _ => CaseHeader(block).HeaderBody.Value switch
        {
            AlonzoHeaderBody alonzo => alonzo.BlockNumber,
            BabbageHeaderBody babbage => babbage.BlockNumber,
            _ => throw new InvalidOperationException("A header body with no case.")
        }
    };
}

public class ReadApiValueTests(ITestOutputHelper output)
{
    // The fixture inventory: kind, epoch, slot, own hash (facade) and PrevBlock (model members) of the Byron fixtures,
    // so that the links between them, and the epoch-boundary blocks, are known before OutsideHashes.tsv names a boundary block's hash.
    [Fact]
    public void FixtureInventoryPrintsTheByronChain()
    {
        foreach (string file in ReadApiFixtures.InventoryFiles)
        {
            Block block = ReadApiFixtures.Load(file, out BlockWithEra? envelope);
            string kind;
            ulong epoch;
            string prev;
            switch (block.Value)
            {
                case ByronMainBlock main:
                    kind = "main";
                    epoch = main.Header.ConsensusData.SlotId.Epoch;
                    prev = main.Header.PrevBlock.ToString();
                    break;
                case ByronEbBlock boundary:
                    kind = "boundary";
                    epoch = boundary.Header.ConsensusData.Epoch;
                    prev = boundary.Header.PrevBlock.ToString();
                    break;
                default:
                    throw new InvalidOperationException($"{file} is not a Byron block.");
            }
            output.WriteLine($"BLOCK-INVENTORY\t{file}\tera-number={envelope!.Value.EraNumber}\tkind={kind}\tepoch={epoch}\tslot={ReadApiFixtures.CaseSlot(block)}\thash={Facade.BlockHashText(block)}\tprev={prev}");
        }
    }

    [Theory]
    [InlineData("byron1.block", Era.Byron, Era.Byron)]
    [InlineData("byron2.block", Era.Byron, Era.Byron)]
    [InlineData("byron3.block", Era.Byron, Era.Byron)]
    [InlineData("byron4.block", Era.Byron, Era.Byron)]
    [InlineData("byron5.block", Era.Byron, Era.Byron)]
    [InlineData("byron6.block", Era.Byron, Era.Byron)]
    [InlineData("byron7.block", Era.Byron, Era.Byron)]
    [InlineData("byron8.block", Era.Byron, Era.Byron)]
    [InlineData("genesis.block", Era.Byron, Era.Byron)]
    [InlineData("shelley1.block", null, Era.Shelley)]
    [InlineData("allegra1.block", null, Era.Allegra)]
    [InlineData("mary1.block", null, Era.Mary)]
    [InlineData("alonzo.block", null, null)]
    [InlineData("babbage.block", Era.Babbage, null)]
    [InlineData("conway.block", Era.Conway, null)]
    public void FacadeEqualsTheCaseMembers(string file, Era? blockEra, Era? preciseEra)
    {
        Block block = ReadApiFixtures.Load(file, out BlockWithEra? envelope);

        Assert.Equal(ReadApiFixtures.CaseSlot(block), Facade.Slot(block));
        Assert.Equal(ReadApiFixtures.CaseHeight(block), Facade.Height(block));
        Assert.Equal(blockEra, Facade.EraOf(block));
        if (envelope is { } era)
        {
            Assert.Equal(preciseEra, Facade.PreciseEra(era));
        }
        else
        {
            Assert.Null(preciseEra);
        }

        List<string> expectedBodies = [.. ReadApiFixtures.CaseBodies(block).Select(static body => ReadApiFixtures.Hex(body.Raw))];
        List<string> viaForeach = [];
        foreach (TransactionBody body in Facade.TransactionBodies(block))
        {
            viaForeach.Add(ReadApiFixtures.Hex(body.Raw));
        }
        List<string> viaLinq = [.. Facade.TransactionBodies(block).Select(static body => ReadApiFixtures.Hex(body.Raw))];
        List<string> again = [];
        foreach (TransactionBody body in Facade.TransactionBodies(block))
        {
            again.Add(ReadApiFixtures.Hex(body.Raw));
        }
        Assert.Equal(expectedBodies, viaForeach);
        Assert.Equal(expectedBodies, viaLinq);
        Assert.Equal(expectedBodies, again);

        List<string> expectedSets = [.. ReadApiFixtures.CaseWitnessSets(block).Select(static set => ReadApiFixtures.Hex(set.Raw))];
        List<string> setsViaForeach = [];
        foreach (TransactionWitnessSet set in Facade.TransactionWitnessSets(block))
        {
            setsViaForeach.Add(ReadApiFixtures.Hex(set.Raw));
        }
        List<string> setsViaLinq = [.. Facade.TransactionWitnessSets(block).Select(static set => ReadApiFixtures.Hex(set.Raw))];
        Assert.Equal(expectedSets, setsViaForeach);
        Assert.Equal(expectedSets, setsViaLinq);

        foreach (TransactionBody body in ReadApiFixtures.CaseBodies(block))
        {
            List<string> expectedInputs = [.. ReadApiFixtures.CaseInputs(body).Select(static input => ReadApiFixtures.Hex(input.Raw))];
            List<string> inputs = [];
            foreach (TransactionInput input in Facade.Inputs(body))
            {
                inputs.Add(ReadApiFixtures.Hex(input.Raw));
            }
            List<string> inputsViaLinq = [.. Facade.Inputs(body).Select(static input => ReadApiFixtures.Hex(input.Raw))];
            Assert.Equal(expectedInputs, inputs);
            Assert.Equal(expectedInputs, inputsViaLinq);

            List<string> expectedOutputs = [.. ReadApiFixtures.CaseOutputs(body).Select(static output => ReadApiFixtures.Hex(output.Raw))];
            List<string> outputs = [];
            foreach (TransactionOutput output in Facade.Outputs(body))
            {
                outputs.Add(ReadApiFixtures.Hex(output.Raw));
            }
            List<string> outputsViaLinq = [.. Facade.Outputs(body).Select(static output => ReadApiFixtures.Hex(output.Raw))];
            Assert.Equal(expectedOutputs, outputs);
            Assert.Equal(expectedOutputs, outputsViaLinq);
            Assert.Equal(ReadApiFixtures.CaseFee(body), Facade.Fee(body));
        }
    }

    // The outside values. A row of TestData/OutsideHashes.tsv: fixture (repository path), kind (block, header, body), the outside lower-case text,
    // its source, its licence and the sha256 of the source.
    public static TheoryData<string, string, string> HashRows()
    {
        TheoryData<string, string, string> rows = [];
        foreach (string[] cells in HashFile())
        {
            rows.Add(cells[0], cells[1], cells[2]);
        }
        return rows;
    }

    private static List<string[]> HashFile() =>
    [
        .. File.ReadAllLines(ReadApiFixtures.TestData("OutsideHashes.tsv"))
            .Where(static line => line.Length > 0 && line[0] != '#')
            .Select(static line => line.Split('\t'))
    ];

    [Fact]
    public void HashRowsAreCompleteAndCoverByronMainAndBoundaryBlocks()
    {
        List<string[]> rows = HashFile();
        Assert.All(rows, static cells =>
        {
            Assert.Equal(6, cells.Length);
            Assert.All(cells, static cell => Assert.False(string.IsNullOrWhiteSpace(cell)));
            Assert.Contains(cells[1], ReadApiFixtures.KindNames);
            Assert.Matches("^[0-9a-f]{64}$", cells[2]);
            Assert.Matches("^[0-9a-f]{64}$", cells[5]);
        });
        List<object?> blocks = [.. rows
            .Where(static cells => cells[1] == "block")
            .Select(static cells => CborSerializer.Deserialize<BlockWithEra>(ReadApiFixtures.FixtureBytes(cells[0])).Block.Value)];
        Assert.Contains(blocks, static value => value is ByronMainBlock);
        Assert.Contains(blocks, static value => value is ByronEbBlock);
    }

    [Theory]
    [MemberData(nameof(HashRows))]
    public void HashesEqualTheOutsideValues(string fixture, string kind, string expected)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        byte[] bytes = ReadApiFixtures.FixtureBytes(fixture);
        switch (kind)
        {
            case "block":
                Assert.Equal(expected, Facade.BlockHashText(CborSerializer.Deserialize<BlockWithEra>(bytes).Block));
                break;
            case "header":
                Assert.Equal(expected, Facade.HeaderHashText(Facade.Header(CborSerializer.Deserialize<BlockWithEra>(bytes).Block)));
                break;
            case "body":
                Assert.Equal(expected, Facade.BodyHashText(CborSerializer.Deserialize<PostMaryTransaction>(bytes).Body));
                break;
            default:
                throw new InvalidOperationException(kind);
        }
    }

    // The ledger writes a VRF certificate as [output, proof]: a 64-byte output, then an 80-byte proof.
    [Theory]
    [InlineData("babbage.block")]
    [InlineData("conway.block")]
    public void AVrfResultNamesItsOutputAndProof(string file)
    {
        VrfCert result = Facade.VrfResult(ReadApiFixtures.CaseHeader(ReadApiFixtures.Load(file)).HeaderBody);
        Assert.Equal((64, 80), (result.Output.Length, result.Proof.Length));
    }

    [Fact]
    public void AShelleyHeaderNamesTheOutputAndProofOfBothVrfCertificates()
    {
        AlonzoHeaderBody shelley = Assert.IsType<AlonzoHeaderBody>(ReadApiFixtures.CaseHeader(ReadApiFixtures.Load("shelley1.block")).HeaderBody.Value);
        Assert.Equal((64, 80, 64, 80), (shelley.NonceVrf.Output.Length, shelley.NonceVrf.Proof.Length, shelley.LeaderVrf.Output.Length, shelley.LeaderVrf.Proof.Length));
    }

    // What is absent or refused stays so; an Alonzo-shaped header answers OperationalCert and ProtocolVersion from its own fields.
    [Fact]
    public void AbsentAndDefaultAnswersAreKept()
    {
        Block byronMain = ReadApiFixtures.Load("byron2.block");
        Block boundary = ReadApiFixtures.Load("genesis.block");
        Block conway = ReadApiFixtures.Load("conway.block");

        _ = Assert.Throws<NotSupportedException>(() => Facade.Header(byronMain));
        _ = Assert.Throws<NotSupportedException>(() => Facade.Header(boundary));
        BlockHeaderBody alonzoShaped = ReadApiFixtures.CaseHeader(ReadApiFixtures.Load("alonzo.block")).HeaderBody;
        _ = Assert.Throws<NotSupportedException>(() => Facade.VrfResult(alonzoShaped));
        AlonzoHeaderBody alonzoFields = Assert.IsType<AlonzoHeaderBody>(alonzoShaped.Value);
        OperationalCert alonzoCert = Facade.OperationalCertOf(alonzoShaped);
        Assert.Equal((Convert.ToHexString(alonzoFields.OperationalCertHotVkey.Span), alonzoFields.OperationalCertSequenceNumber, alonzoFields.OperationalCertKesPeriod, Convert.ToHexString(alonzoFields.OperationalCertSigma.Span)),
            (Convert.ToHexString(alonzoCert.HotVkey.Span), alonzoCert.SequenceNumber, alonzoCert.KesPeriod, Convert.ToHexString(alonzoCert.Sigma.Span)));
        ProtocolVersion alonzoVersion = Facade.ProtocolVersionOf(alonzoShaped);
        Assert.Equal((alonzoFields.ProtocolMajor, alonzoFields.ProtocolMinor), (alonzoVersion.Major, alonzoVersion.Minor));
        Assert.Equal(0UL, Facade.Height(boundary));
        Assert.Equal(0UL, Facade.Fee(ReadApiFixtures.CaseBodies(byronMain)[0]));
        Assert.True(Facade.Fee(ReadApiFixtures.CaseBodies(conway)[0]) > 0);

        Exception refusedBlock = CborUnionWire.Uninitialized(nameof(Block));
        AssertRefused(refusedBlock, () => Facade.Slot(default));
        AssertRefused(refusedBlock, () => Facade.Height(default));
        AssertRefused(refusedBlock, () => Facade.EraOf(default));
        AssertRefused(refusedBlock, () => Facade.Header(default));
        AssertRefused(refusedBlock, () => Facade.TransactionBodies(default));
        AssertRefused(refusedBlock, () => Facade.TransactionWitnessSets(default));
        Exception refusedBody = CborUnionWire.Uninitialized(nameof(TransactionBody));
        AssertRefused(refusedBody, () => Facade.Inputs(default));
        AssertRefused(refusedBody, () => Facade.Outputs(default));
        AssertRefused(refusedBody, () => Facade.Fee(default));
        AssertRefused(CborUnionWire.Uninitialized(nameof(TransactionWitnessSet)), () => Facade.HasRedeemers(default));
        AssertRefused(CborUnionWire.Uninitialized(nameof(BlockHeaderBody)), () => Facade.VrfResult(default));
    }

    private static void AssertRefused(Exception expected, Action action)
    {
        Exception actual = Assert.ThrowsAny<Exception>(action);
        Assert.Equal(expected.GetType(), actual.GetType());
        Assert.Equal(expected.Message, actual.Message);
    }

    // A Byron input of another variant is skipped: byron2's first transaction with the first input's variant byte changed from 0 to 1.
    [Fact]
    public void AByronInputOfAnotherVariantIsSkipped()
    {
        ByronTx original = Assert.IsType<ByronTx>(ReadApiFixtures.CaseBodies(ReadApiFixtures.Load("byron2.block"))[0].Value);
        byte[] raw = original.Raw.ToArray();
        // Inside the transaction bytes an input is [variant, #6.24(bytes)]: 82 00 D8 18.
        ReadOnlySpan<byte> marker = [0x82, 0x00, 0xD8, 0x18];
        int at = raw.AsSpan().IndexOf(marker);
        Assert.True(at >= 0, "The first input starts with 82 00 D8 18.");
        raw[at + 1] = 1;
        ByronTx patched = ByronTx.Read(raw);
        Assert.Equal(1, patched.Inputs.First().Variant);

        List<string> expected = [.. original.Inputs.Skip(1).Select(static input => ReadApiFixtures.Hex(TransactionInput.Read(input.Data.Value).Raw))];
        Assert.True(original.Inputs.Count >= 1, "The first transaction has an input to skip.");
        Assert.Equal(original.Inputs.Count, Facade.Inputs(original).Count());
        List<string> actual = [];
        foreach (TransactionInput input in Facade.Inputs(patched))
        {
            actual.Add(ReadApiFixtures.Hex(input.Raw));
        }
        Assert.Equal(expected, actual);
    }

    // A default list enumerates nothing, by foreach and as an IEnumerable.
    [Fact]
    public void ADefaultListIsEmpty()
    {
        long walked = 0;
        foreach (TransactionBody body in default(TransactionBodyList)) { walked += body.Raw.Length + 1; }
        foreach (TransactionWitnessSet set in default(TransactionWitnessSetList)) { walked += set.Raw.Length + 1; }
        foreach (TransactionInput input in default(TransactionInputList)) { walked += input.Raw.Length + 1; }
        foreach (TransactionOutput output in default(TransactionOutputList)) { walked += output.Raw.Length + 1; }
        Assert.Equal(0, walked);
        Assert.Empty(default(TransactionBodyList));
        Assert.Empty(default(TransactionWitnessSetList));
        Assert.Empty(default(TransactionInputList));
        Assert.Empty(default(TransactionOutputList));
    }

    // The four lists work with LINQ and a spread, and give the elements the case members give.
    [Fact]
    public void ListsWorkWithLinq()
    {
        Block block = ReadApiFixtures.Load("conway.block");
        List<TransactionBody> bodies = ReadApiFixtures.CaseBodies(block);
        Assert.Equal(bodies.Count, block.TransactionBodies.Count());
        Assert.Equal(ReadApiFixtures.Hex(bodies[0].Raw), ReadApiFixtures.Hex(block.TransactionBodies.First().Raw));
        List<TransactionBody> bodySpread = [.. block.TransactionBodies];
        Assert.Equal(bodies.Count, bodySpread.Count);

        List<TransactionWitnessSet> sets = ReadApiFixtures.CaseWitnessSets(block);
        Assert.Equal(sets.Count, block.TransactionWitnessSets.Count());
        Assert.Equal(ReadApiFixtures.Hex(sets[0].Raw), ReadApiFixtures.Hex(block.TransactionWitnessSets.First().Raw));
        List<TransactionWitnessSet> setSpread = [.. block.TransactionWitnessSets];
        Assert.Equal(sets.Count, setSpread.Count);

        TransactionBody body = bodies[0];
        List<TransactionInput> inputs = ReadApiFixtures.CaseInputs(body);
        Assert.Equal(inputs.Count, body.Inputs.Count());
        Assert.Equal(ReadApiFixtures.Hex(inputs[0].Raw), ReadApiFixtures.Hex(body.Inputs.First().Raw));
        List<TransactionInput> inputSpread = [.. body.Inputs];
        Assert.Equal(inputs.Count, inputSpread.Count);

        List<TransactionOutput> outputs = ReadApiFixtures.CaseOutputs(body);
        Assert.Equal(outputs.Count, body.Outputs.Count());
        Assert.Equal(ReadApiFixtures.Hex(outputs[0].Raw), ReadApiFixtures.Hex(body.Outputs.First().Raw));
        List<TransactionOutput> outputSpread = [.. body.Outputs];
        Assert.Equal(outputs.Count, outputSpread.Count);
    }
}
