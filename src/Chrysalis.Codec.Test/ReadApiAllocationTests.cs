using System.Runtime.CompilerServices;
using System.Text.Json;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Test;

// Read API, allocations. Each Walk member is the facade form of one measured walk; the facts below measure it against the era's own members or against zero.
// A walk returns a count of bytes it saw (never a negative number for a present list) so that nothing is dead code; -1 means "absent".
internal static partial class Facade
{
    internal static long WalkBodies(Block block)
    {
        long n = 0;
        foreach (TransactionBody body in block.TransactionBodies)
        {
            n += body.Raw.Length;
        }
        return n;
    }

    internal static long WalkWitnessSets(Block block)
    {
        long n = 0;
        foreach (TransactionWitnessSet set in block.TransactionWitnessSets)
        {
            n += set.Raw.Length;
        }
        return n;
    }

    internal static long WalkInputs(TransactionBody body)
    {
        long n = 0;
        foreach (TransactionInput input in body.Inputs)
        {
            n += input.Raw.Length;
        }
        return n;
    }

    internal static long WalkOutputs(TransactionBody body)
    {
        long n = 0;
        foreach (TransactionOutput output in body.Outputs)
        {
            n += output.Raw.Length;
        }
        return n;
    }

    internal static int BlockHashLength(Block block) => block.Hash.AsSpan().Length;

    internal static int HeaderHashLength(BlockHeader header) => header.Hash.AsSpan().Length;

    internal static int BodyHashLength(TransactionBody body) => body.Hash.AsSpan().Length;

    internal static long WalkInvalidTransactions(Block block)
    {
        if (block.InvalidTransactions is not { } list) { return -1; }
        long n = 0;
        foreach (int index in list) { n += index + 1; }
        return n;
    }

    internal static long WalkCollateral(TransactionBody body)
    {
        if (body.Collateral is not { } list) { return -1; }
        long n = 0;
        foreach (TransactionInput item in list) { n += item.Raw.Length; }
        return n;
    }

    internal static long WalkRequiredSigners(TransactionBody body)
    {
        if (body.RequiredSigners is not { } list) { return -1; }
        long n = 0;
        foreach (KeyHash item in list) { n += item.AsSpan().Length; }
        return n;
    }

    internal static long WalkReferenceInputs(TransactionBody body)
    {
        if (body.ReferenceInputs is not { } list) { return -1; }
        long n = 0;
        foreach (TransactionInput item in list) { n += item.Raw.Length; }
        return n;
    }

    internal static long WalkProposalProcedures(TransactionBody body)
    {
        if (body.ProposalProcedures is not { } list) { return -1; }
        long n = 0;
        foreach (ProposalProcedure item in list) { n += item.Raw.Length; }
        return n;
    }

    internal static long WalkVKeyWitnesses(TransactionWitnessSet set)
    {
        if (set.VKeyWitnessSet is not { } list) { return -1; }
        long n = 0;
        foreach (VKeyWitness item in list) { n += item.Raw.Length; }
        return n;
    }

    internal static long WalkBootstrapWitnesses(TransactionWitnessSet set)
    {
        if (set.BootstrapWitnessSet is not { } list) { return -1; }
        long n = 0;
        foreach (BootstrapWitness item in list) { n += item.Raw.Length; }
        return n;
    }

    internal static long WalkPlutusV1Scripts(TransactionWitnessSet set)
    {
        if (set.PlutusV1ScriptSet is not { } list) { return -1; }
        long n = 0;
        foreach (ReadOnlyMemory<byte> item in list) { n += item.Length; }
        return n;
    }

    internal static long WalkPlutusV2Scripts(TransactionWitnessSet set)
    {
        if (set.PlutusV2ScriptSet is not { } list) { return -1; }
        long n = 0;
        foreach (ReadOnlyMemory<byte> item in list) { n += item.Length; }
        return n;
    }

    internal static long WalkPlutusV3Scripts(TransactionWitnessSet set)
    {
        if (set.PlutusV3ScriptSet is not { } list) { return -1; }
        long n = 0;
        foreach (ReadOnlyMemory<byte> item in list) { n += item.Length; }
        return n;
    }

    internal static long WalkByronTransactions(ByronMainBlock block)
    {
        long n = 0;
        foreach (ByronTxPayload item in block.ByronTransactions) { n += item.Raw.Length; }
        return n;
    }

    internal static long WalkCertificates(TransactionBody body)
    {
        if (body.Certificates is not { } list) { return -1; }
        long n = 0;
        foreach (Certificate item in list) { n += item.Raw.Length; }
        return n;
    }

    internal static long WalkNativeScripts(TransactionWitnessSet set)
    {
        if (set.NativeScriptSet is not { } list) { return -1; }
        long n = 0;
        foreach (NativeScript item in list) { n += item.Raw.Length; }
        return n;
    }

    internal static long WalkPlutusData(TransactionWitnessSet set)
    {
        if (set.PlutusDataSet is not { } list) { return -1; }
        long n = 0;
        foreach (PlutusData item in list) { n += item.Raw.Length; }
        return n;
    }

    // The facade form of the benchmark row DecodeBlockReadInputs (deserialize the envelope, its block, every body, every input).
    internal static long BlockRow(byte[] bytes)
    {
        long total = 0;
        foreach (TransactionBody body in CborSerializer.Deserialize<BlockWithEra>(bytes).Block.TransactionBodies)
        {
            foreach (TransactionInput input in body.Inputs)
            {
                total += (long)input.Index + input.Raw.Length;
            }
        }
        return total;
    }

    // The facade form of the benchmark row DecodeTransactionInputs (deserialize the transaction, its body, every input).
    internal static long TransactionRow(byte[] bytes)
    {
        long total = 0;
        foreach (TransactionInput input in CborSerializer.Deserialize<PostMaryTransaction>(bytes).Body.Inputs)
        {
            total += (long)input.Index + input.Raw.Length;
        }
        return total;
    }

    internal static (ulong, bool) Metadata<T>(T value) where T : struct, ICborType => (value.ConstrIndex, value.IsIndefinite);
}

public class ReadApiAllocationTests(ITestOutputHelper output)
{
    private static readonly PostMaryTransaction LedgerConway = LoadLedgerConway();

    private static PostMaryTransaction LoadLedgerConway()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(ReadApiFixtures.TestData("X7CliGoldens.json")));
        JsonElement row = document.RootElement.GetProperty("rows").EnumerateArray()
            .Single(static candidate => candidate.GetProperty("id").GetString() == "ledger-conway");
        return CborSerializer.Deserialize<PostMaryTransaction>(Convert.FromHexString(row.GetProperty("cborHex").GetString()!));
    }

    // conway.block with its last item (the empty list of invalid transactions, 0x80) replaced by [1]: a hand-written vector.
    private static Block ConwayWithInvalidTransaction()
    {
        byte[] bytes = Convert.FromHexString(File.ReadAllText(ReadApiFixtures.TestData("conway.block")).Trim());
        Assert.Equal(0x80, bytes[^1]);
        byte[] patched = [.. bytes[..^1], 0x81, 0x01];
        return ConwayBlock.Read(patched);
    }

    private static long Bytes(Action action) => AllocationAssert.Measure(action, action);

    private static long FirstOf(string file, out TransactionBody body)
    {
        Block block = ReadApiFixtures.Load(file);
        List<TransactionBody> bodies = ReadApiFixtures.CaseBodies(block);
        Assert.NotEmpty(bodies);
        body = bodies[0];
        return bodies.Count;
    }

    // The inputs of a held body, walked with foreach, allocate nothing.
    [Theory]
    [InlineData("conway.block")]
    [InlineData("babbage.block")]
    [InlineData("alonzo.block")]
    public void InputsOfAHeldBodyAllocateNothing(string file)
    {
        _ = FirstOf(file, out TransactionBody body);
        Assert.True(Facade.WalkInputs(body) > 0, "The first body has inputs.");
        long sink = 0;
        long bytes = Bytes(() => sink += Facade.WalkInputs(body));
        output.WriteLine($"R1 {file}: {bytes} B");
        Assert.Equal(0L, bytes);
        Assert.True(sink > 0);
    }

    // The bodies of a held block allocate nothing: each body is handed out in place, with no case box.
    [Theory]
    [InlineData("byron2.block")]
    [InlineData("shelley1.block")]
    [InlineData("allegra1.block")]
    [InlineData("mary1.block")]
    [InlineData("alonzo.block")]
    [InlineData("babbage.block")]
    [InlineData("conway.block")]
    public void BodiesAllocateNothing(string file)
    {
        Block block = ReadApiFixtures.Load(file);
        Assert.Equal(FloorBodies(block), Facade.WalkBodies(block));
        long sink = 0;
        long facade = Bytes(() => sink += Facade.WalkBodies(block));
        output.WriteLine($"R2 {file}: facade {facade} B");
        Assert.Equal(0L, facade);
        Assert.True(sink > 0);
    }

    // The outputs of a held body and the witness sets of a held block allocate nothing: each element is handed out in place, with no case box.
    [Theory]
    [InlineData("byron2.block")]
    [InlineData("shelley1.block")]
    [InlineData("allegra1.block")]
    [InlineData("mary1.block")]
    [InlineData("alonzo.block")]
    [InlineData("babbage.block")]
    [InlineData("conway.block")]
    public void OutputsAndWitnessSetsAllocateNothing(string file)
    {
        Block block = ReadApiFixtures.Load(file);
        _ = FirstOf(file, out TransactionBody body);
        object? heldBlock = block.Value;
        object? heldBody = body.Value;
        Assert.Equal(FloorOutputs(heldBody), Facade.WalkOutputs(body));
        Assert.Equal(FloorWitnessSets(heldBlock), Facade.WalkWitnessSets(block));
        long outputsSink = 0;
        long setsSink = 0;
        long outputsFacade = Bytes(() => outputsSink += Facade.WalkOutputs(body));
        long setsFacade = Bytes(() => setsSink += Facade.WalkWitnessSets(block));
        output.WriteLine($"R3 {file}: outputs facade {outputsFacade} B, witness sets facade {setsFacade} B");
        Assert.Equal(0L, outputsFacade);
        Assert.Equal(0L, setsFacade);
        Assert.True(outputsSink > 0);
        Assert.True(setsSink > 0 || file == "byron2.block"); // a Byron block has no witness sets
    }

    // The inputs of every Byron transaction in byron2.block allocate nothing.
    [Fact]
    public void ByronInputsAllocateNothing()
    {
        List<TransactionBody> bodies = ReadApiFixtures.CaseBodies(ReadApiFixtures.Load("byron2.block"));
        Assert.NotEmpty(bodies);
        Assert.All(bodies, static body => Assert.True(Facade.WalkInputs(body) > 0));
        long sink = 0;
        long bytes = Bytes(() =>
        {
            foreach (TransactionBody body in bodies)
            {
                sink += Facade.WalkInputs(body);
            }
        });
        output.WriteLine($"R4 byron2.block: {bytes} B");
        Assert.Equal(0L, bytes);
        Assert.True(sink > 0);
    }

    // The hash of a held block, header and body allocates nothing.
    [Fact]
    public void HashesAllocateNothing()
    {
        Block block = ReadApiFixtures.Load("conway.block");
        BlockHeader header = ReadApiFixtures.CaseHeader(block);
        TransactionBody body = ReadApiFixtures.CaseBodies(block)[0];
        Block byron = ReadApiFixtures.Load("byron2.block");
        long sink = 0;
        long blockBytes = Bytes(() => sink += Facade.BlockHashLength(block));
        long byronBytes = Bytes(() => sink += Facade.BlockHashLength(byron));
        long headerBytes = Bytes(() => sink += Facade.HeaderHashLength(header));
        long bodyBytes = Bytes(() => sink += Facade.BodyHashLength(body));
        output.WriteLine($"R5: block {blockBytes} B, Byron block {byronBytes} B, header {headerBytes} B, body {bodyBytes} B");
        Assert.Equal(0L, blockBytes);
        Assert.Equal(0L, byronBytes);
        Assert.Equal(0L, headerBytes);
        Assert.Equal(0L, bodyBytes);
        Assert.True(sink > 0);
    }

    // The 11 lists of plain elements (structs and bytes) allocate nothing when walked.
    [Theory]
    [InlineData("InvalidTransactions")]
    [InlineData("Collateral")]
    [InlineData("RequiredSigners")]
    [InlineData("ReferenceInputs")]
    [InlineData("ProposalProcedures")]
    [InlineData("VKeyWitnessSet")]
    [InlineData("BootstrapWitnessSet")]
    [InlineData("PlutusV1ScriptSet")]
    [InlineData("PlutusV2ScriptSet")]
    [InlineData("PlutusV3ScriptSet")]
    [InlineData("ByronTransactions")]
    public void ListsOfPlainElementsAllocateNothing(string member)
    {
        TransactionBody body = LedgerConway.Body;
        TransactionWitnessSet set = LedgerConway.Witnesses;
        Block withInvalid = ConwayWithInvalidTransaction();
        ByronMainBlock byron = Assert.IsType<ByronMainBlock>(ReadApiFixtures.Load("byron2.block").Value);
        Func<long> walk = member switch
        {
            "InvalidTransactions" => () => Facade.WalkInvalidTransactions(withInvalid),
            "Collateral" => () => Facade.WalkCollateral(body),
            "RequiredSigners" => () => Facade.WalkRequiredSigners(body),
            "ReferenceInputs" => () => Facade.WalkReferenceInputs(body),
            "ProposalProcedures" => () => Facade.WalkProposalProcedures(body),
            "VKeyWitnessSet" => () => Facade.WalkVKeyWitnesses(set),
            "BootstrapWitnessSet" => () => Facade.WalkBootstrapWitnesses(set),
            "PlutusV1ScriptSet" => () => Facade.WalkPlutusV1Scripts(set),
            "PlutusV2ScriptSet" => () => Facade.WalkPlutusV2Scripts(set),
            "PlutusV3ScriptSet" => () => Facade.WalkPlutusV3Scripts(set),
            "ByronTransactions" => () => Facade.WalkByronTransactions(byron),
            _ => throw new InvalidOperationException(member)
        };
        Assert.True(walk() > 0, $"{member} is present and not empty on its fixture.");
        long sink = 0;
        long bytes = Bytes(() => sink += walk());
        output.WriteLine($"R6 {member}: {bytes} B");
        Assert.Equal(0L, bytes);
        Assert.True(sink > 0);
    }

    // The three lists of union elements allocate only the case box of each element, the floor of a walk of the model member.
    [Theory]
    [InlineData("Certificates")]
    [InlineData("NativeScriptSet")]
    [InlineData("PlutusDataSet")]
    public void ListsOfUnionElementsAllocateOnlyTheirCaseBoxes(string member)
    {
        ConwayTransactionBody conway = Assert.IsType<ConwayTransactionBody>(LedgerConway.Body.Value);
        PostAlonzoTransactionWitnessSet postAlonzo = Assert.IsType<PostAlonzoTransactionWitnessSet>(LedgerConway.Witnesses.Value);
        TransactionBody body = LedgerConway.Body;
        TransactionWitnessSet set = LedgerConway.Witnesses;
        Func<long> facade = member switch
        {
            "Certificates" => () => Facade.WalkCertificates(body),
            "NativeScriptSet" => () => Facade.WalkNativeScripts(set),
            "PlutusDataSet" => () => Facade.WalkPlutusData(set),
            _ => throw new InvalidOperationException(member)
        };
        Func<long> floor = member switch
        {
            "Certificates" => () => FloorCertificates(conway),
            "NativeScriptSet" => () => FloorNativeScripts(postAlonzo),
            "PlutusDataSet" => () => FloorPlutusData(postAlonzo),
            _ => throw new InvalidOperationException(member)
        };
        Assert.True(facade() > 0, $"{member} is present and not empty on its fixture.");
        Assert.Equal(floor(), facade());
        long sink = 0;
        long floorBytes = Bytes(() => sink += floor());
        long facadeBytes = Bytes(() => sink += facade());
        output.WriteLine($"R7 {member}: floor {floorBytes} B, facade {facadeBytes} B");
        Assert.True(floorBytes > 0, "The model member's own walk makes one case box per element.");
        Assert.Equal(floorBytes, facadeBytes);
        Assert.True(sink > 0);
    }

    // The facade form of the benchmark row DecodeBlockReadInputs allocates nothing.
    [Fact]
    public void BlockRowAllocatesNothing()
    {
        byte[] bytes = File.ReadAllBytes(FirstFixture("block-*.cbor"));
        Assert.Equal(BlockFloorRow(bytes), Facade.BlockRow(bytes));
        long sink = 0;
        long facade = Bytes(() => sink += Facade.BlockRow(bytes));
        output.WriteLine($"F1 {facade} B");
        Assert.True(sink > 0);
        Assert.Equal(0L, facade);
    }

    // The same for the benchmark row DecodeTransactionInputs.
    [Fact]
    public void TransactionRowAllocatesNothing()
    {
        byte[] bytes = File.ReadAllBytes(FirstFixture("tx-*.cbor"));
        Assert.Equal(TransactionFloorRow(bytes), Facade.TransactionRow(bytes));
        long sink = 0;
        long facade = Bytes(() => sink += Facade.TransactionRow(bytes));
        output.WriteLine($"F2 {facade} B");
        Assert.True(sink > 0);
        Assert.Equal(0L, facade);
    }

    // A match on a held block, on its header body, on a held body and on its witness set, and the slot of a block, allocate nothing: no case box is made.
    [Fact]
    public void MatchAllocatesNothing()
    {
        BlockWithEra envelope = CborSerializer.Deserialize<BlockWithEra>(File.ReadAllBytes(FirstFixture("block-*.cbor")));
        PostMaryTransaction transaction = CborSerializer.Deserialize<PostMaryTransaction>(File.ReadAllBytes(FirstFixture("tx-*.cbor")));
        int sink = 0;
        long block = Bytes(() => sink += envelope.Block is ConwayBlock matched ? matched.Raw.Length : 0);
        long body = Bytes(() => sink += transaction.Body is ConwayTransactionBody matched ? matched.Raw.Length : 0);
        long header = Bytes(() => sink += envelope.Block.Header.HeaderBody is BabbageHeaderBody ? 1 : 0);
        long slot = Bytes(() => sink += envelope.Block.Slot > 0 ? 1 : 0);
        long witnesses = Bytes(() => sink += transaction.Witnesses is PostAlonzoTransactionWitnessSet ? 1 : 0);
        output.WriteLine($"block match {block} B, body match {body} B, header body match {header} B, slot {slot} B, witness set match {witnesses} B");
        Assert.True(sink > 0);
        BlockHeaderBody headerBody = envelope.Block.Header.HeaderBody;
        Assert.True(headerBody is BabbageHeaderBody);
        Assert.True(transaction.Witnesses is PostAlonzoTransactionWitnessSet);
        Assert.Equal(BabbageHeaderBody.Read(headerBody.Raw).Slot, envelope.Block.Slot);
        Assert.Equal((0L, 0L, 0L, 0L, 0L), (block, body, header, slot, witnesses));
    }

    // The ICborType answers of a header body, a witness set and an output held as open-ended bytes allocate nothing: each answer reads the stored bytes, and no case box is made.
    [Fact]
    public void MetadataAllocatesNothing()
    {
        BlockHeaderBody headerBody = BlockHeaderBody.Read(Convert.FromHexString("9F" + X16UnionTests.BabbageHeaderWire[2..] + "FF"));
        TransactionWitnessSet witnessSet = TransactionWitnessSet.Read(Convert.FromHexString("BF0080FF"));
        TransactionOutput txOutput = TransactionOutput.Read(Convert.FromHexString($"9F581D{new string('0', 58)}00FF"), out _);
        (ulong, bool)[] answers = new (ulong, bool)[3];
        long bytes = Bytes(() =>
        {
            answers[0] = Facade.Metadata(headerBody);
            answers[1] = Facade.Metadata(witnessSet);
            answers[2] = Facade.Metadata(txOutput);
        });
        output.WriteLine($"metadata {bytes} B");
        Assert.All(answers, static answer => Assert.Equal((0UL, true), answer));
        Assert.Equal(0L, bytes);
    }

    // The benchmark project's own fixtures, read in place (no copy): the first file of each kind, as AuditBenchmarks orders them.
    private static string FirstFixture(string pattern) => Directory
        .GetFiles(Path.Combine(FreshReencodeTests.RepositoryRoot(), "benchmarks", "Chrysalis.Benchmarks", "fixtures"), pattern)
        .Order(StringComparer.Ordinal)
        .First();

    // The values the facade is checked against, read from a held block or body by its case. A conversion of a case to a union makes no box now, so the body overloads are no floor:
    // they only keep the shape of the value checks.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static TransactionBody Box(AlonzoTransactionBody body) => body;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static TransactionBody Box(BabbageTransactionBody body) => body;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static TransactionBody Box(ConwayTransactionBody body) => body;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static TransactionBody Box(ByronTx body) => body;

    private static long FloorBodies(Block block)
    {
        long n = 0;
        switch (block.Value)
        {
            case ByronMainBlock byron:
                foreach (ByronTxPayload payload in byron.Body.TxPayload) { n += Box(payload.Transaction).Raw.Length; }
                break;
            case AlonzoCompatibleBlock alonzo:
                foreach (AlonzoTransactionBody body in alonzo.TransactionBodies) { n += Box(body).Raw.Length; }
                break;
            case BabbageBlock babbage:
                foreach (BabbageTransactionBody body in babbage.TransactionBodies) { n += Box(body).Raw.Length; }
                break;
            case ConwayBlock conway:
                foreach (ConwayTransactionBody body in conway.TransactionBodies) { n += Box(body).Raw.Length; }
                break;
            default:
                break;
        }
        return n;
    }

    private static long FloorWitnessSets(object? held)
    {
        long n = 0;
        switch (held)
        {
            case AlonzoCompatibleBlock alonzo:
                foreach (PostAlonzoTransactionWitnessSet set in alonzo.TransactionWitnessSets) { n += set.Raw.Length; }
                break;
            case BabbageBlock babbage:
                foreach (PostAlonzoTransactionWitnessSet set in babbage.TransactionWitnessSets) { n += set.Raw.Length; }
                break;
            case ConwayBlock conway:
                foreach (PostAlonzoTransactionWitnessSet set in conway.TransactionWitnessSets) { n += set.Raw.Length; }
                break;
            default:
                break;
        }
        return n;
    }

    private static long FloorOutputs(object? held)
    {
        long n = 0;
        switch (held)
        {
            case ByronTx byron:
                foreach (ByronTxOut output in byron.Outputs) { n += output.Raw.Length; }
                break;
            case AlonzoTransactionBody alonzo:
                foreach (TransactionOutput output in alonzo.Outputs) { n += output.Raw.Length; }
                break;
            case BabbageTransactionBody babbage:
                foreach (TransactionOutput output in babbage.Outputs) { n += output.Raw.Length; }
                break;
            case ConwayTransactionBody conway:
                foreach (TransactionOutput output in conway.Outputs) { n += output.Raw.Length; }
                break;
            default:
                break;
        }
        return n;
    }

    private static long FloorCertificates(ConwayTransactionBody body)
    {
        long n = 0;
        foreach (Certificate item in body.Certificates!.Value) { n += item.Raw.Length; }
        return n;
    }

    private static long FloorNativeScripts(PostAlonzoTransactionWitnessSet set)
    {
        long n = 0;
        foreach (NativeScript item in set.NativeScripts!.Value) { n += item.Raw.Length; }
        return n;
    }

    private static long FloorPlutusData(PostAlonzoTransactionWitnessSet set)
    {
        long n = 0;
        foreach (PlutusData item in set.PlutusDataSet!.Value) { n += item.Raw.Length; }
        return n;
    }

    // The benchmark rows through the era's own members, for their value check only: deserialize, the block's case, each body converted to the union,
    // then the body's own list of inputs.
    private static long BlockFloorRow(byte[] bytes)
    {
        long total = 0;
        Block block = CborSerializer.Deserialize<BlockWithEra>(bytes).Block;
        ConwayBlock conway = Assert.IsType<ConwayBlock>(block.Value);
        foreach (ConwayTransactionBody body in conway.TransactionBodies)
        {
            _ = Box(body);
            foreach (TransactionInput input in body.Inputs)
            {
                total += (long)input.Index + input.Raw.Length;
            }
        }
        return total;
    }

    private static long TransactionFloorRow(byte[] bytes)
    {
        long total = 0;
        TransactionBody body = CborSerializer.Deserialize<PostMaryTransaction>(bytes).Body;
        ConwayTransactionBody conway = Assert.IsType<ConwayTransactionBody>(body.Value);
        foreach (TransactionInput input in conway.Inputs)
        {
            total += (long)input.Index + input.Raw.Length;
        }
        return total;
    }
}
