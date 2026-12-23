using System.Buffers;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Test;

// Block, TransactionBody, BlockHeaderBody, TransactionWitnessSet and TransactionOutput as lazy unions. A matched case is a view of the caller's bytes; a matched block is indexed at the match. No expected value comes from
// the code under test: a view is compared with the indexed read of the same bytes, and offsets, refusals and bytes are written out as hex.
public class LazyUnionTests
{
    private const string Body = "A3008001800200";
    private const string TransactionTail = "A0F5F6";

    // A transaction whose body has one input (index 0, at byte 39) and no outputs.
    private static readonly string OneInputTransaction = "84A30081825820" + new string('0', 64) + "0001800200" + TransactionTail;

    private static readonly string BlockHeaderHex = $"82{EraUnionAccessTests.BabbageHeaderWire}40";

    // The shortest Conway block that holds the given bodies: header, bodies, no witness sets, no auxiliary data, no invalid transactions.
    private static string ConwayBlockHex(string bodies) => $"85{BlockHeaderHex}{bodies}80A080";

    // The lost block: indefinite length, with only its header and bodies; as the bytes of the block alone and as the block of an era-7 envelope.
    private static (byte[] Bytes, Block Block) LostBlock()
    {
        byte[] lost = Convert.FromHexString($"9F{BlockHeaderHex}82{Body}{Body}FF");
        byte[] enveloped = [0x82, 0x07, .. lost];
        return (lost, CborSerializer.Deserialize<BlockWithEra>(enveloped).Block);
    }

    private static TransactionBody BodyOf(string bodyHex) => CborSerializer.Deserialize<PostMaryTransaction>(Convert.FromHexString($"84{bodyHex}{TransactionTail}")).Body;

    private static bool IsConway(Block block) => block is ConwayBlock;

    private static bool IsCbor(TransactionBody body) => body is ICborType;

    // The value of a member as something comparable: a case, list or union by its bytes, a failure by its type.
    private static object? Outcome(PropertyInfo property, object target)
    {
        try
        {
            return property.GetValue(target) switch
            {
                ICborType cbor => ReadApiFixtures.Hex(cbor.Raw),
                ReadOnlyMemory<byte> bytes => ReadApiFixtures.Hex(bytes),
                object value => value,
                null => null
            };
        }
        catch (TargetInvocationException error)
        {
            return error.InnerException!.GetType();
        }
    }

    // Every public property of the case a union matches equals the same property of the index read from the same bytes, or both fail the same way, and writes the same bytes; the match is a view of the union's slice and the index is not.
    private static void AssertViewEqualsIndex<TUnion>(TUnion union) where TUnion : struct, IUnion, ICborType
    {
        object indexed = union.Value ?? throw new InvalidOperationException("A union with no case.");
        object?[] arguments = [null];
        Assert.True((bool)typeof(TUnion).GetMethod("TryGetValue", [indexed.GetType().MakeByRefType()])!.Invoke(union, arguments)!, $"{typeof(TUnion).Name} did not match {indexed.GetType().Name}.");
        object matched = arguments[0]!;
        PropertyInfo isView = matched.GetType().GetProperty("_isView", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.True((bool)isView.GetValue(matched)!, $"{matched.GetType().Name} is not a view at the match.");
        Assert.False((bool)isView.GetValue(indexed)!, $"{indexed.GetType().Name} is a view after the index.");
        PropertyInfo raw = matched.GetType().GetProperty("Raw")!;
        Assert.True(union.Raw.Equals((ReadOnlyMemory<byte>)raw.GetValue(matched)!) && union.Raw.Equals((ReadOnlyMemory<byte>)raw.GetValue(indexed)!), $"{matched.GetType().Name} does not hold the union's slice.");
        foreach (PropertyInfo property in matched.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            Assert.True(Equals(Outcome(property, indexed), Outcome(property, matched)), $"{matched.GetType().Name}.{property.Name} differs between the view and the index.");
        }
        ArrayBufferWriter<byte>[] written = [new(), new()];
        MethodInfo write = matched.GetType().GetMethod("Write", [typeof(IBufferWriter<byte>), matched.GetType()])!;
        _ = write.Invoke(null, [written[0], matched]);
        _ = write.Invoke(null, [written[1], indexed]);
        Assert.Equal(ReadApiFixtures.Hex(written[1].WrittenMemory), ReadApiFixtures.Hex(written[0].WrittenMemory));
    }

    [Theory]
    [InlineData("byron2.block")]
    [InlineData("shelley1.block")]
    [InlineData("allegra1.block")]
    [InlineData("mary1.block")]
    [InlineData("alonzo.block")]
    [InlineData("babbage.block")]
    [InlineData("conway.block")]
    public void AMatchedCaseEqualsItsIndexedCase(string file)
    {
        Block block = ReadApiFixtures.Load(file);
        foreach (TransactionBody body in ReadApiFixtures.CaseBodies(block))
        {
            AssertViewEqualsIndex(body);
            foreach (TransactionOutput txOutput in Facade.Outputs(body))
            {
                AssertViewEqualsIndex(txOutput);
            }
        }
        foreach (TransactionWitnessSet set in Facade.TransactionWitnessSets(block))
        {
            AssertViewEqualsIndex(set);
        }
        if (file != "byron2.block")
        {
            AssertViewEqualsIndex(Facade.Header(block).HeaderBody);
        }
    }

    [Fact]
    public void AMatchedDijkstraBodyEqualsItsIndexedCase()
    {
        string[] row = FreshReencodeTests.LocalRows().Select(static candidate => (string[])candidate).Single(static candidate => candidate[2] == "Dijkstra");
        byte[] bytes = FreshReencodeTests.Verified(ReadApiFixtures.TestData(row[1]), row[0]);
        DijkstraTransaction transaction = Assert.IsType<DijkstraTransaction>(Transaction.Read(bytes, Era.Dijkstra).Value);
        TransactionBody body = transaction.Body;
        TransactionWitnessSet witnesses = transaction.Witnesses;
        AssertViewEqualsIndex(body);
        AssertViewEqualsIndex(witnesses);
    }

    // The bytes a union reports are a slice of the caller's array, at the offset the hex puts them.
    [Fact]
    public void RawsAreSlicesOfTheInputArray()
    {
        byte[] transaction = Convert.FromHexString($"84{Body}{TransactionTail}");
        AssertSlice(transaction, CborSerializer.Deserialize<PostMaryTransaction>(transaction).Body.Raw, 1, Body.Length / 2);
        byte[] block = Convert.FromHexString($"8207{ConwayBlockHex("80")}");
        AssertSlice(block, CborSerializer.Deserialize<BlockWithEra>(block).Block.Raw, 2, block.Length - 2);
    }

    private static void AssertSlice(byte[] input, ReadOnlyMemory<byte> raw, int offset, int length)
    {
        Assert.True(MemoryMarshal.TryGetArray(raw, out ArraySegment<byte> segment));
        Assert.Same(input, segment.Array);
        Assert.Equal((offset, length), (segment.Offset, segment.Count));
    }

    // An indefinite-length body is written back as it was read, and its case says so.
    [Fact]
    public void AnIndefiniteBodyIsWrittenBackAsRead()
    {
        TransactionBody body = BodyOf("BF008001800200FF");
        ArrayBufferWriter<byte> output = new();
        TransactionBody.Write(output, body);
        Assert.Equal("BF008001800200FF", Convert.ToHexString(output.WrittenSpan));
        Assert.True(body is ConwayTransactionBody { IsIndefinite: true });
    }

    // A value reads the bytes as they are now, not as they were when it was made.
    [Fact]
    public void ReusedBufferIsReadAsItIsNow()
    {
        byte[] transaction = Convert.FromHexString(OneInputTransaction);
        byte[] rented = ArrayPool<byte>.Shared.Rent(transaction.Length);
        try
        {
            transaction.CopyTo(rented, 0);
            PostMaryTransaction decoded = CborSerializer.Deserialize<PostMaryTransaction>(rented.AsMemory(0, transaction.Length));
            Assert.Equal(0UL, decoded.Body.Inputs.First().Index);
            rented[39] = 5;
            Assert.Equal(5UL, decoded.Body.Inputs.First().Index);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    // A repeated key 0 and a body that is not a map are refused where the body is read: at tx.Body, and at the body's own step of a foreach.
    [Theory]
    [InlineData("A200800080")]
    [InlineData("80")]
    public void ARepeatedKeyAndANonMapBodyAreRefusedAtTheirStep(string bad)
    {
        _ = Assert.ThrowsAny<CborDecodeException>(() => BodyOf(bad));
        Block block = CborSerializer.Deserialize<BlockWithEra>(Convert.FromHexString($"8207{ConwayBlockHex($"82{Body}{bad}")}")).Block;
        int seen = 0;
        _ = Assert.ThrowsAny<CborDecodeException>(() =>
        {
            foreach (TransactionBody body in block.TransactionBodies)
            {
                seen += body.Raw.Length;
            }
        });
        Assert.Equal(Body.Length / 2, seen);
    }

    // An input that is complete CBOR but not an array is refused at the input's own step of a foreach with CborDecodeException, as LINQ over the same inputs refuses them.
    [Theory]
    [InlineData("A300810501800200")]
    public void BadInputsAreRefusedAtTheirStepAsLinqRefusesThem(string bad)
    {
        TransactionBody body = BodyOf(bad);
        _ = Assert.ThrowsAny<CborDecodeException>(() => { foreach (TransactionInput input in body.Inputs) { _ = input.Index; } });
        _ = Assert.ThrowsAny<CborDecodeException>(() => body.Inputs.ToList());
    }

    // A body with no key 0 is refused where the transaction's body is read, before any input is stepped.
    [Fact]
    public void ABodyWithNoInputsIsRefusedWhereTheBodyIsRead() =>
        _ = Assert.ThrowsAny<CborDecodeException>(() => BodyOf("A201800200"));

    // A body without key 0, 1 or 2 is not checked as foreach steps over a Conway block's bodies: the view is yielded and its getter refuses it with CborDecodeException, and LINQ over the same bodies refuses it at the step.
    [Theory]
    [InlineData("A201800200", 0)]
    [InlineData("A200800200", 1)]
    [InlineData("A200800180", 2)]
    public void ABodyWithARequiredKeyMissingIsAViewRefusedAtItsGetterAndByLinqAtTheStep(string bad, int key)
    {
        Block block = CborSerializer.Deserialize<BlockWithEra>(Convert.FromHexString($"8207{ConwayBlockHex($"81{bad}")}")).Block;
        int seen = 0;
        foreach (TransactionBody body in block.TransactionBodies)
        {
            seen += body.Raw.Length;
            _ = Assert.ThrowsAny<CborDecodeException>(() => key switch { 0 => body.Inputs.ToList(), 1 => body.Outputs.ToList(), _ => body.Fee });
        }
        Assert.Equal(Convert.FromHexString(bad).Length, seen);
        _ = Assert.ThrowsAny<CborDecodeException>(() => block.TransactionBodies.ToList());
    }

    // An era block with a wrong definite item count is refused when the envelope gives its block.
    [Fact]
    public void AnEraBlockWithAWrongItemCountIsRefusedAtTheBlock()
    {
        BlockWithEra envelope = CborSerializer.Deserialize<BlockWithEra>(Convert.FromHexString($"82078382{EraUnionAccessTests.BabbageHeaderWire}408080"));
        _ = Assert.ThrowsAny<CborDecodeException>(() => envelope.Block);
    }

    // ToString names the case and decodes nothing; through ICborType a union answers 0 and, for an open-ended value, true (the matched case keeps its own values).
    [Fact]
    public void ToStringNamesTheCaseAndICborTypeAnswersZeroAndTrueForAnOpenEndedBody()
    {
        Assert.Equal("TransactionBody(ConwayTransactionBody)", BodyOf(Body).ToString());
        Block conwayBlock = ReadApiFixtures.Load("conway.block");
        Assert.Equal("Block(ConwayBlock)", conwayBlock.ToString());
        Assert.Equal("TransactionBody(default)", default(TransactionBody).ToString());
        TransactionBody indefinite = BodyOf("BF008001800200FF");
        Assert.True(((ICborType)indefinite).IsIndefinite);
        Assert.Equal(0UL, ((ICborType)indefinite).ConstrIndex);
    }

    // IUnion.Value is the indexed case, a view equals the indexed case of the same slice, and the case records keep their size (the view flag sits in padding).
    [Fact]
    public void ValueIsTheIndexedCaseAViewEqualsItAndRecordsKeepTheirSize()
    {
        TransactionBody body = BodyOf(Body);
        ConwayTransactionBody indexed = ConwayTransactionBody.Read(body.Raw);
        Assert.Equal(indexed, Assert.IsType<ConwayTransactionBody>(((IUnion)body).Value));
        Assert.True(body is ConwayTransactionBody view && view.Equals(indexed));
        Type[] cases = [.. typeof(Block).GetConstructors().Concat(typeof(TransactionBody).GetConstructors()).Select(static constructor => constructor.GetParameters()).Where(static parameters => parameters.Length == 1).Select(static parameters => parameters[0].ParameterType)];
        Assert.Equal(11, cases.Length);
        foreach (Type type in cases)
        {
            int slices = type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Count(static field => field.FieldType == typeof(ReadOnlyMemory<byte>));
            int size = (int)typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf))!.MakeGenericMethod(type).Invoke(null, null)!;
            Assert.Equal((slices * Unsafe.SizeOf<ReadOnlyMemory<byte>>()) + 8, size);
        }
    }

    // Default holds no case and matches null; HasValue and TryGetValue answer for the case a union holds.
    [Fact]
    public void DefaultHoldsNothingAndTryGetValueAnswersForTheHeldCase()
    {
        Assert.False(default(Block).HasValue);
        Assert.True(default(TransactionBody) is null);
        Assert.False(default(TransactionBody).TryGetValue(out ConwayTransactionBody _));
        TransactionBody body = BodyOf(Body);
        Assert.True(body.HasValue);
        Assert.True(body.TryGetValue(out ConwayTransactionBody conway));
        Assert.Equal(ConwayTransactionBody.Read(body.Raw), conway);
        Assert.False(body.TryGetValue(out BabbageTransactionBody _));
        Block block = ReadApiFixtures.Load("conway.block");
        Assert.True(block.TryGetValue(out ConwayBlock held));
        Assert.Equal(ConwayBlock.Read(block.Raw), held);
    }

    // A union made from a case keeps its bytes; Detach() copies them, so it survives an overwrite of the source; a union made from a case with no bytes
    // holds that case, whose Value is its box, and is refused when written.
    [Fact]
    public void AConstructedUnionKeepsItsBytesAndDetachSurvivesAnOverwrite()
    {
        byte[] bytes = Convert.FromHexString(OneInputTransaction);
        TransactionBody body = CborSerializer.Deserialize<PostMaryTransaction>(bytes).Body;
        TransactionBody made = new(ConwayTransactionBody.Read(body.Raw));
        Assert.True(made.Equals(body));
        TransactionBody detached = body.Detach();
        bytes[39] = 5;
        Assert.Equal(5UL, body.Inputs.First().Index);
        Assert.Equal(0UL, detached.Inputs.First().Index);
        Assert.False(detached.Equals(body));
        Assert.False(default(Block).Detach().HasValue);
        Block empty = new(default(ConwayBlock));
        Assert.True(empty.HasValue);
        Assert.True(empty is ConwayBlock { Raw.IsEmpty: true });
        Assert.True(Assert.IsType<ConwayBlock>(empty.Value).Raw.IsEmpty);
        _ = Assert.Throws<CborValidationException>(() => Block.Write(new ArrayBufferWriter<byte>(), empty));
    }

    // A repeated key outside 0 to 63 is not refused by the scan, a case-type match does not throw, and the indexed read refuses it.
    [Fact]
    public void ARepeatedKeyOutsideTheKeySetIsAccepted()
    {
        TransactionBody body = BodyOf("A5008001800200184000184000");
        Assert.True(body is ConwayTransactionBody);
        _ = Assert.ThrowsAny<CborDecodeException>(() => body.Value);
        _ = Assert.ThrowsAny<CborDecodeException>(() => ConwayTransactionBody.Read(body.Raw));
        _ = Assert.ThrowsAny<CborDecodeException>(() => IsCbor(body));
    }

    // A lost block, where it is refused: what indexes the lost block (a match, Value, TryGetValue) refuses it with the CborDecodeException the wrapped read gave at blockWithEra.Block.
    [Fact]
    public void ALostBlockIsRefusedAsADecodeErrorWhereItIsIndexed()
    {
        Block block = LostBlock().Block;
        _ = Assert.ThrowsAny<CborDecodeException>(() => IsConway(block));
        _ = Assert.ThrowsAny<CborDecodeException>(() => block.Value);
        _ = Assert.ThrowsAny<CborDecodeException>(() => block.TryGetValue(out ConwayBlock _));
        _ = Assert.ThrowsAny<CborDecodeException>(() => IsConway(block.Detach()));
    }

    // A lost block: an indefinite-length era block with only its header and bodies is wrapped (the case's own read refuses it: it runs out of bytes for the members after the break).
    // The members that are there read as for the well-formed block; a missing member is refused when it is read; what indexes the block is the row above; the case's own read refuses it with the reader's CborException.
    // On a well-formed block, the invalid transactions and the auxiliary data (which ReadApiValueTests does not read) equal those of the indexed case.
    [Fact]
    public void AnIndefiniteBlockWithItsLastItemsMissingIsReadThroughTheFacade()
    {
        (byte[] lost, Block block) = LostBlock();
        Block indexed = ConwayBlock.Read(Convert.FromHexString($"85{BlockHeaderHex}82{Body}{Body}82A0A0A080"));
        AssertFacade(block, indexed);
        _ = Assert.ThrowsAny<CborDecodeException>(() => block.AuxiliaryDataSet());
        _ = Assert.ThrowsAny<SAIB.Cbor.CborException>(() => ConwayBlock.Read(lost));
        Block fixture = ReadApiFixtures.Load("conway.block");
        Assert.Equal(Assert.IsType<ConwayBlock>(fixture.Value).InvalidTransactions?.ToArray() ?? [], fixture.InvalidTransactions()?.ToArray() ?? []);
        Assert.Equal(AuxiliaryRows(Assert.IsType<ConwayBlock>(fixture.Value).AuxiliaryDataSet.Value.ToDictionary()), AuxiliaryRows(fixture.AuxiliaryDataSet()));
    }

    // Every block member of the facade that the bytes hold, against the members of the indexed case (the witness sets: ReadApiValueTests.FacadeEqualsTheCaseMembers).
    private static void AssertFacade(Block block, Block indexed)
    {
        ConwayBlock expected = Assert.IsType<ConwayBlock>(indexed.Value);
        Assert.Equal(ReadApiFixtures.CaseSlot(indexed), block.Slot);
        Assert.Equal(ReadApiFixtures.CaseHeight(indexed), block.Height);
        Assert.Equal(Era.Conway, block.Era);
        Assert.Equal(expected.Header.Hash.ToString(), block.Hash.ToString());
        Assert.Equal(ReadApiFixtures.Hex(expected.Header.Raw), ReadApiFixtures.Hex(block.Header.Raw));
        List<string> bodies = [.. ReadApiFixtures.CaseBodies(indexed).Select(static body => ReadApiFixtures.Hex(body.Raw))];
        List<string> viaForeach = [];
        foreach (TransactionBody body in block.TransactionBodies)
        {
            viaForeach.Add(ReadApiFixtures.Hex(body.Raw));
        }
        List<string> viaLinq = [.. block.TransactionBodies.Select(static body => ReadApiFixtures.Hex(body.Raw))];
        Assert.Equal(bodies, viaForeach);
        Assert.Equal(bodies, viaLinq);
    }

    private static List<string> AuxiliaryRows(Dictionary<int, AuxiliaryData> set) =>
        [.. set.OrderBy(static pair => pair.Key).Select(static pair => $"{pair.Key}:{ReadApiFixtures.Hex(pair.Value.Raw)}")];
}
