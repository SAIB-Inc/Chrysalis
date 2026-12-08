using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;

namespace Chrysalis.Codec.Test;

// X47: types that contain themselves are read and written at the depth a maximum-size transaction can carry.
// The chain is the blueprint form; the tree is the `union` struct form; the self record has a field of its own type;
// the branch is a record union (an abstract record whose cases derive from it). Tree and branch share their bytes.
[CborSerializable, CborUnion]
public partial interface IX47Chain : ICborType;

[CborSerializable, CborConstr(0)]
public partial record X47Link([CborOrder(0)] IX47Chain Next) : CborRecord, IX47Chain;

[CborSerializable, CborConstr(1)]
public partial record X47End() : CborRecord, IX47Chain;

[CborSerializable, CborUnion]
public readonly partial union X47Tree(X47Leaf, X47Node) : ICborType;

[CborSerializable, CborConstr(0)]
public partial record X47Leaf() : CborRecord;

[CborSerializable, CborConstr(1)]
public partial record X47Node([CborOrder(0)] X47Tree Left, [CborOrder(1)] X47Tree Right) : CborRecord;

[CborSerializable, CborList]
public partial record X47Self([CborOrder(0)] long Value, [CborOrder(1)] X47Self? Next) : CborRecord;

[CborSerializable, CborUnion]
public abstract partial record X47Branch : CborRecord;

[CborSerializable, CborConstr(0)]
public partial record X47Bud() : X47Branch;

[CborSerializable, CborConstr(1)]
public partial record X47Fork([CborOrder(0)] X47Branch Left, [CborOrder(1)] X47Branch Right) : X47Branch;

// A union told apart by shape: two list cases of two items each, so its reader is the one that probes each case's shape.
// A level is `82 00` and the end `82 00 60`; the generator reads the two cases as overlapping (CHCB002), so no row reads a valid value of this union and the malformed rows end in `00`.
[CborSerializable, CborUnion]
public partial interface IX47Shape : ICborType;

[CborSerializable, CborList]
public partial record X47ShapeEnd([CborOrder(0)] long Value, [CborOrder(1)] string Name) : CborRecord, IX47Shape;

[CborSerializable, CborList]
public partial record X47ShapeLink([CborOrder(0)] long Value, [CborOrder(1)] IX47Shape Next) : CborRecord, IX47Shape;

public enum X47Shape
{
    Chain,
    Tree,
    Self,
    Branch,
}

// The shapes whose reader reports a malformed innermost item: the chain, the self record and the union told apart by shape.
public enum X47Malformed
{
    Chain,
    Self,
    ShapeUnion,
}

// Each deep row is its own fact, so one filter selects one row: a row that overflows the stack ends the test host.
public class X47DeepNestingTests
{
    [Fact]
    public void R1_ChainRead() => X47Shapes.AssertRead(X47Shape.Chain, X47Shapes.Small);

    [Fact]
    public void R2_TreeRead() => X47Shapes.AssertRead(X47Shape.Tree, X47Shapes.Small);

    [Fact]
    public void R3_ChainWrite() => X47Shapes.AssertWrite(X47Shape.Chain, X47Shapes.Small);

    [Fact]
    public void R4_TreeWrite() => X47Shapes.AssertWrite(X47Shape.Tree, X47Shapes.Small);

    [Fact]
    public void R5_SelfRead() => X47Shapes.AssertRead(X47Shape.Self, X47Shapes.Small);

    [Fact]
    public void R6_SelfWrite() => X47Shapes.AssertWrite(X47Shape.Self, X47Shapes.Small);

    [Fact]
    public void R7_BranchRead() => X47Shapes.AssertRead(X47Shape.Branch, X47Shapes.Small);

    [Fact]
    public void L1_ChainRead() => X47Shapes.AssertRead(X47Shape.Chain, X47Shapes.Default);

    [Fact]
    public void L2_TreeRead() => X47Shapes.AssertRead(X47Shape.Tree, X47Shapes.Default);

    [Fact]
    public void L3_ChainWrite() => X47Shapes.AssertWrite(X47Shape.Chain, X47Shapes.Default);

    [Fact]
    public void L4_TreeWrite() => X47Shapes.AssertWrite(X47Shape.Tree, X47Shapes.Default);

    [Fact]
    public void L5_SelfRead() => X47Shapes.AssertRead(X47Shape.Self, X47Shapes.Default);

    [Fact]
    public void L6_SelfWrite() => X47Shapes.AssertWrite(X47Shape.Self, X47Shapes.Default);

    [Fact]
    public void L7_BranchRead() => X47Shapes.AssertRead(X47Shape.Branch, X47Shapes.Default);
}

// The same four shapes where the base holds: the types, the byte builders and the walkers are right.
public class X47NestingTests
{
    [Theory]
    [InlineData(X47Shape.Chain, X47Shapes.Small)]
    [InlineData(X47Shape.Tree, X47Shapes.Small)]
    [InlineData(X47Shape.Self, X47Shapes.Small)]
    [InlineData(X47Shape.Branch, X47Shapes.Small)]
    [InlineData(X47Shape.Chain, X47Shapes.Default)]
    [InlineData(X47Shape.Tree, X47Shapes.Default)]
    [InlineData(X47Shape.Self, X47Shapes.Default)]
    [InlineData(X47Shape.Branch, X47Shapes.Default)]
    public void C1_ShapeAtDepthEightReadsWalksWritesAndRoundTrips(X47Shape shape, int stackBytes) =>
        X47Shapes.AssertRoundTrip(shape, 8, stackBytes);

    [Theory]
    [InlineData(X47Shape.Chain)]
    [InlineData(X47Shape.Tree)]
    [InlineData(X47Shape.Self)]
    public void C2_ShapeAtDepth256ReadsAndWritesOnASmallStack(X47Shape shape) =>
        X47Shapes.AssertRoundTrip(shape, 256, X47Shapes.Small);

    // The error for a malformed innermost item, at depth 8, with the values it has always had.
    [Theory]
    [InlineData(X47Malformed.Chain)]
    [InlineData(X47Malformed.Self)]
    [InlineData(X47Malformed.ShapeUnion)]
    public void CE_AMalformedInnermostItemAtDepthEightIsReportedWithTheseValues(X47Malformed shape) =>
        X47Shapes.AssertFailure(X47Shapes.Failure(shape, 8, X47Shapes.Small), shape, 8);
}

// The helper that generated code calls when the stack runs low, and the error a malformed innermost item gives at depth.
public class X47FreshStackTests(ITestOutputHelper output)
{
    private static readonly byte[] Three = [1, 2, 3];

    [Fact]
    public void H1_ReadReturnsTheValueAndTheCountFromAnotherThread()
    {
        int caller = Environment.CurrentManagedThreadId;
        int ran = caller;
        int result = CborFreshStackWire.Read((data, out consumed) =>
        {
            ran = Environment.CurrentManagedThreadId;
            consumed = data.Length;
            return 42;
        }, Three, out int bytesConsumed);

        Assert.Equal(42, result);
        Assert.Equal(3, bytesConsumed);
        Assert.NotEqual(caller, ran);
    }

    [Fact]
    public void H2_AnExceptionOfTheWorkArrivesAsTheSameObject()
    {
        InvalidOperationException error = new("x47");
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => CborFreshStackWire.Read<int>((_, out consumed) =>
        {
            consumed = 0;
            throw error;
        }, Three, out _)));
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => CborFreshStackWire.Write((_, _) => throw error, new ArrayBufferWriter<byte>(), 1)));
    }

    // Inside a union trial, an error that a reader records on the new thread is the one the caller takes, as without the hop:
    // the final error of the union carries the recorded field path and offset.
    [Fact]
    public void H3_AReadTrialTravelsToTheNewThreadAndBack()
    {
        CborReadTrial previous = CborError.BeginReadTrial();
        try
        {
            (string TypePath, int Offset, string Actual, string Expected) direct = Finished(viaHelper: false);
            (string TypePath, int Offset, string Actual, string Expected) hopped = Finished(viaHelper: true);
            Assert.Equal("X47.Union.X47.Field.X47.Inner", direct.TypePath);
            Assert.Equal(3, direct.Offset);
            Assert.Equal(direct, hopped);
        }
        finally
        {
            CborError.EndReadTrial(previous);
        }

        static (string TypePath, int Offset, string Actual, string Expected) Finished(bool viaHelper)
        {
            Exception error = CborError.Decode(Three, 1, "X47.Inner", "expected text");
            int Fail(ReadOnlyMemory<byte> data, out int consumed)
            {
                consumed = 0;
                _ = CborError.ShouldWrapReader(error, data, 2, 2, true, "X47.Field", typeof(int));
                throw error;
            }

            Exception thrown = Assert.ThrowsAny<Exception>(() =>
            {
                _ = viaHelper ? CborFreshStackWire.Read(Fail, Three, out _) : Fail(Three, out _);
            });
            Assert.Same(error, thrown);
            CborDecodeException finished = Assert.IsAssignableFrom<CborDecodeException>(
                CborError.FinishReadTrial(thrown, CborError.TakeReadTrial(thrown), Three, "X47.Union"));
            return (finished.TypePath, finished.Offset, finished.Actual, finished.Expected);
        }
    }

    [Fact]
    public void H4_WriteWritesTheBytesOfTheWorkIntoTheCallersBuffer()
    {
        ArrayBufferWriter<byte> buffer = new();
        CborFreshStackWire.Write((target, value) =>
        {
            Span<byte> span = target.GetSpan(2);
            span[0] = (byte)value;
            span[1] = 9;
            target.Advance(2);
        }, buffer, 7);

        byte[] expected = [7, 9];
        Assert.Equal(expected, buffer.WrittenSpan.ToArray());
    }

    // A thread asks to hop only when its stack has run low: not at any distance below its first guarded call that it can afford, and not again at the top.
    [Fact]
    public void H5_AThreadHopsOnlyWhenItsStackRunsLow() => X47Shapes.OnStack(X47Shapes.Small, () =>
    {
        Assert.False(CborFreshStackWire.ShouldHop());
        Assert.False(Below(30, CborFreshStackWire.ShouldHop));
        Assert.False(Below(70, CborFreshStackWire.ShouldHop));
        Assert.False(Below(100, CborFreshStackWire.ShouldHop));
        Assert.False(Below(600, CborFreshStackWire.ShouldHop));
        Assert.False(CborFreshStackWire.ShouldHop());
    });

    // Asks from about the given number of kilobytes below the caller.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Below(int kilobytes, Func<bool> ask)
    {
        if (kilobytes == 0)
        {
            return ask();
        }

        Span<byte> pad = stackalloc byte[1024];
        pad.Fill(1);
        bool answer = Below(kilobytes - 1, ask);
        return answer || pad[512] == 0;
    }

    // The innermost item is an integer where a chain item belongs: at the most a maximum-size transaction can carry (5,460 levels)
    // the error names the same expectation as at depth 8, its offset is the position of that item, three bytes a level,
    // its path names every level once, and it holds at most three exceptions, not one for each level.
    [Fact]
    public void E1_AMalformedInnermostItemFailsTheSameWayAtDepthEightAndAtTheMaximum()
    {
        CborDecodeException deep = X47Shapes.Failure(X47Malformed.Chain, 5_460, X47Shapes.Small);
        X47Shapes.AssertBuiltOnce(deep);
        X47Shapes.AssertFailure(deep, X47Malformed.Chain, 5_460);
        Assert.Equal(185_738, deep.Message.Length);
    }

    // A record that holds its own type reports an error in that field once, whatever the depth; the same values as at depth 8.
    [Fact]
    public void E2_AMalformedSelfRecordIsReportedOnceWithTheValuesOfDepthEight()
    {
        CborDecodeException deep = X47Shapes.Failure(X47Malformed.Self, 8_191, X47Shapes.Small);
        X47Shapes.AssertBuiltOnce(deep);
        X47Shapes.AssertFailure(deep, X47Malformed.Self, 8_191);
    }

    // A union told apart by shape adds a level in two places, the field and the union: 8,190 levels, still one error.
    [Fact]
    public void E3_AMalformedShapeUnionIsReportedOnceAtTheMaximumDepth()
    {
        CborDecodeException deep = X47Shapes.Failure(X47Malformed.ShapeUnion, 8_190, X47Shapes.Small);
        X47Shapes.AssertBuiltOnce(deep);
        X47Shapes.AssertFailure(deep, X47Malformed.ShapeUnion, 8_190);
    }

    // On a 256 KB thread a stack-low check leaves about 128 KB; reporting a malformed chain 300 levels deep has to fit in it.
    [Fact]
    public void E4_AMalformedChainIsReportedOnASmallThread()
    {
        CborDecodeException deep = X47Shapes.Failure(X47Malformed.Chain, 300, X47Shapes.Tiny);
        X47Shapes.AssertBuiltOnce(deep);
        X47Shapes.AssertFailure(deep, X47Malformed.Chain, 300);
    }

    // A guard, not the proof of the hop rule (M2 is): a valid 12 KB tree that is bushy from its 20th level down is read in well under 20 ms.
    // The fastest of 20 warm reads goes to the test output; a time bound that separated the two states would be flaky on a loaded machine.
    [Fact]
    public void M1_ABushyTreeIsReadInUnder20Milliseconds()
    {
        byte[] bytes = X47Shapes.BushyTree();
        Assert.Equal(12_405, bytes.Length);
        double fastest = double.MaxValue;
        X47Shapes.OnStack(X47Shapes.Small, () =>
        {
            _ = X47Tree.Read(bytes, out int warm);
            Assert.Equal(12_405, warm);
            for (int run = 0; run < 20; run++)
            {
                long start = Stopwatch.GetTimestamp();
                _ = X47Tree.Read(bytes, out int consumed);
                fastest = Math.Min(fastest, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                Assert.Equal(12_405, consumed);
            }
        });

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"M1 fastest of 20 reads: {fastest:F3} ms"));
        Assert.True(fastest < 20, string.Create(CultureInfo.InvariantCulture, $"the fastest of 20 reads took {fastest:F3} ms"));
    }

    // The proof that the bushy tree is read without a hop: the same tree with the last leaf of its complete tree malformed, read on a 1.5 MB thread.
    // An exception that crosses a hop is thrown again on the calling thread, and its stack trace gains a "--- End of stack trace from previous location ---"
    // line for each crossing. None of the exceptions of this read has one, because every node was read on the thread of its parent.
    [Fact]
    public void M2_AReadOfTheBushyTreeStaysOnItsThread()
    {
        byte[] bytes = X47Shapes.BushyTree();
        bytes[12_342] = 0x01;
        Exception? error = null;
        X47Shapes.OnStack(X47Shapes.Small, () => error = Assert.ThrowsAny<CborDecodeException>(() => X47Tree.Read(bytes, out _)));
        Assert.NotNull(error);
        Assert.Equal(0, X47Shapes.InnerChain(error).Sum(static each => (each.StackTrace ?? string.Empty).Split("--- End of stack trace from previous location ---").Length - 1));
    }
}

// What a generated reader's filter does with an error that already holds a typed error: it adds its own level and lets the error go on.
public class X47ErrorContextTests
{
    private static readonly byte[] Data = new byte[16];

    // A reader above a wrapper adds its field's path, and the position of that field, to the wrapper itself.
    [Fact]
    public void U1_AWrapperTakesTheLevelOfTheReaderAboveItInPlace()
    {
        CborDecodeException cause = new(0, "B", "x", "y");
        CborDecodeException wrapper = new(5, "A.B", "x", "y", cause);

        Assert.False(CborError.ShouldWrapReader(wrapper, Data, 2, 7, true, "D.f", typeof(int)));

        AssertAt(wrapper, "D.f.A.B", 12);
        Assert.Equal("CBOR D.f.A.B at byte 12: expected x; actual y.", wrapper.Message);
        Assert.Same(cause, wrapper.InnerException);
        AssertAt(cause, "B", 0);
    }

    // An error that is not yet a wrapper is left to the handler, which wraps it, and nothing about it changes.
    [Fact]
    public void U2_AnErrorThatIsNotAWrapperIsLeftToTheHandlerUnchanged()
    {
        AssertLeft(new CborDecodeException(3, "A", "x", "y"), "A", 3);
        AssertLeft(new CborDecodeException(3, "A", "x", "y", new FormatException("raw")), "A", 3);
        AssertLeft(CborError.DecodeTag("A", "x", 7), "A", 0);
        AssertLeft(new CborDecodeException("custom"), "unknown", -1);
    }

    // A level that is a prefix of the path at the start, or the path itself at any position, adds nothing; a new level adds its path and its position.
    [Fact]
    public void U3_AWrapperTakesALevelOnlyWhenTheLevelIsNew()
    {
        CborDecodeException wrapper = new(5, "A.B", "x", "y", new CborDecodeException(0, "B", "x", "y"));

        Pass(wrapper, "A", 0);
        AssertAt(wrapper, "A.B", 5);
        Pass(wrapper, "A.B", 4);
        AssertAt(wrapper, "A.B", 5);
        Pass(wrapper, "A", 4);
        AssertAt(wrapper, "A.A.B", 9);
        Pass(wrapper, "C", 0);
        AssertAt(wrapper, "C.A.A.B", 9);
        Pass(wrapper, "C.A", 0);
        AssertAt(wrapper, "C.A.A.B", 9);
    }

    // A validation error keeps its type, and an offset of -1 (a write has none) stays -1.
    [Fact]
    public void U4_AValidationWrapperKeepsItsTypeAndItsMissingOffset()
    {
        CborDecodeException cause = new(0, "B", "x", "y");
        CborValidationException wrapper = new(-1, "A.B", "x", "y", cause);

        Assert.False(CborError.ShouldWrapReader(wrapper, Data, 2, 7, true, "D.f", typeof(int)));

        AssertAt(wrapper, "D.f.A.B", -1);
        Assert.Same(cause, wrapper.InnerException);
    }

    // The filter of a union told apart by shape wraps SAIB's error, lets a wrapper take its level in place, and leaves any other exception alone.
    [Fact]
    public void U5_TheUnionFilterWrapsOnlyWhatIsNotYetAWrapper()
    {
        CborDecodeException wrapper = new(5, "A.B", "x", "y", new CborDecodeException(0, "B", "x", "y"));

        Assert.True(CborError.ShouldWrap(new SAIB.Cbor.CborException("raw"), "U"));
        Assert.False(CborError.ShouldWrap(wrapper, "U"));
        AssertAt(wrapper, "U.A.B", 5);
        Assert.False(CborError.ShouldWrap(new InvalidOperationException(), "U"));
    }

    private static void Pass(CborDecodeException error, string path, int itemStart) =>
        Assert.False(CborError.ShouldWrapReader(error, Data, 2, itemStart, true, path, typeof(int)));

    private static void AssertLeft(Exception error, string path, int offset)
    {
        CborDecodeException typed = Assert.IsAssignableFrom<CborDecodeException>(error);
        Assert.True(CborError.ShouldWrapReader(typed, Data, 2, 5, true, "D.f", typeof(int)));
        AssertAt(typed, path, offset);
    }

    private static void AssertAt(CborDecodeException error, string path, int offset)
    {
        Assert.Equal(path, error.TypePath);
        Assert.Equal(offset, error.Offset);
    }
}

// Byte builders, value builders, walkers and the thread helper. Every loop is plain iteration; none of it recurses.
internal static class X47Shapes
{
    // 1.5 MB is what a new secondary thread gets on macOS and Windows; zero asks for the runtime default (8 MB on Linux).
    internal const int Small = 1_572_864;
    internal const int Default = 0;
    // A 256 KB thread: a stack-low check leaves about half of it.
    internal const int Tiny = 262_144;

    // Mainnet maxTxSize is 16,384 bytes: a chain level is 3 bytes and its leaf 3, a tree level 6 and its leaf 3,
    // a self-record level 2 and its end 2.
    internal static int DepthOf(X47Shape shape) => shape switch
    {
        X47Shape.Chain => 5_460,
        X47Shape.Tree or X47Shape.Branch => 2_730,
        X47Shape.Self => 8_191,
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    internal static void AssertRead(X47Shape shape, int stackBytes)
    {
        int depth = DepthOf(shape);
        byte[] bytes = Bytes(shape, depth);
        OnStack(stackBytes, () => Assert.Equal(depth, ReadAndWalk(shape, bytes)));
    }

    internal static void AssertWrite(X47Shape shape, int stackBytes)
    {
        int depth = DepthOf(shape);
        byte[] expected = Bytes(shape, depth);
        OnStack(stackBytes, () => Assert.Equal(expected, Written(shape, depth)));
    }

    internal static void AssertRoundTrip(X47Shape shape, int depth, int stackBytes)
    {
        byte[] bytes = Bytes(shape, depth);
        OnStack(stackBytes, () =>
        {
            Assert.Equal(depth, ReadAndWalk(shape, bytes));
            byte[] written = Written(shape, depth);
            Assert.Equal(bytes, written);
            Assert.Equal(depth, ReadAndWalk(shape, written));
        });
    }

    internal static byte[] Bytes(X47Shape shape, int depth) => shape switch
    {
        X47Shape.Chain => Repeated([0xD8, 0x79, 0x81], depth, [0xD8, 0x7A, 0x80]),
        X47Shape.Self => Repeated([0x82, 0x00], depth, [0x81, 0x00]),
        X47Shape.Tree or X47Shape.Branch => TreeBytes(depth),
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    // Reads the bytes with the type's own reader, counts the levels by a loop, and checks the consumed length and the preserved bytes.
    internal static int ReadAndWalk(X47Shape shape, byte[] bytes) => shape switch
    {
        X47Shape.Chain => WalkChain(bytes),
        X47Shape.Tree => WalkTree(bytes),
        X47Shape.Self => WalkSelf(bytes),
        X47Shape.Branch => WalkBranch(bytes),
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    // Builds the value in code, with no preserved bytes, and writes it with the type's own writer.
    internal static byte[] Written(X47Shape shape, int depth)
    {
        ArrayBufferWriter<byte> output = new();
        switch (shape)
        {
            case X47Shape.Chain:
                IX47Chain chain = new X47End();
                for (int level = 0; level < depth; level++)
                {
                    chain = new X47Link(chain);
                }

                IX47Chain.Write(output, chain);
                break;
            case X47Shape.Tree:
                X47Tree tree = new(new X47Leaf());
                for (int level = depth - 1; level >= 0; level--)
                {
                    X47Tree sibling = new(new X47Leaf());
                    tree = new(level % 2 == 0 ? new X47Node(tree, sibling) : new X47Node(sibling, tree));
                }

                X47Tree.Write(output, tree);
                break;
            case X47Shape.Self:
                X47Self self = new(0, null);
                for (int level = 0; level < depth; level++)
                {
                    self = new(0, self);
                }

                X47Self.Write(output, self);
                break;
            case X47Shape.Branch:
                X47Branch branch = new X47Bud();
                for (int level = depth - 1; level >= 0; level--)
                {
                    branch = level % 2 == 0 ? new X47Fork(branch, new X47Bud()) : new X47Fork(new X47Bud(), branch);
                }

                X47Branch.Write(output, branch);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(shape));
        }

        return [.. output.WrittenSpan];
    }

    // Runs on a new thread so the test runner's own stack cannot mask an overflow; zero is the runtime default size.
    internal static void OnStack(int stackBytes, Action run)
    {
        ExceptionDispatchInfo? error = null;
        Thread thread = stackBytes > 0 ? new(Run, stackBytes) : new(Run);
        thread.Start();
        thread.Join();
        error?.Throw();

        void Run()
        {
            try
            {
                run();
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }
        }
    }

    // A value of the shape, `depth` levels deep, whose innermost item is of the wrong kind, read on a thread of the given stack size; the decode error it gives.
    internal static CborDecodeException Failure(X47Malformed shape, int depth, int stackBytes)
    {
        byte[] bytes = shape switch
        {
            X47Malformed.Chain => Repeated([0xD8, 0x79, 0x81], depth, [0x00]),
            X47Malformed.Self => Repeated([0x82, 0x00], depth, [0x60]),
            X47Malformed.ShapeUnion => Repeated([0x82, 0x00], depth, [0x00]),
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };
        CborDecodeException? failure = null;
        OnStack(stackBytes, () => failure = Assert.ThrowsAny<CborDecodeException>(() => ReadAny(shape, bytes)));
        Assert.NotNull(failure);
        return failure;
    }

    // The values such an error has always had, as literals: the chain names its union once at the bottom and each level's field above it, three bytes a level;
    // the self record keeps the error of its innermost field whatever the depth; the shape union adds a field and a union level, two bytes a level.
    internal static void AssertFailure(CborDecodeException failure, X47Malformed shape, int depth)
    {
        (int offset, string expected, string actual, string path) = shape switch
        {
            X47Malformed.Chain => (3 * depth, "semantic tag", "unsigned integer", Levels("Chrysalis.Codec.Test.X47Link.Next.", depth) + "Chrysalis.Codec.Test.IX47Chain"),
            X47Malformed.Self => (3, "array", "text string", "Chrysalis.Codec.Test.X47Self.Next"),
            X47Malformed.ShapeUnion => (2 * depth, "registered union shape", "unsigned integer",
                Levels("Chrysalis.Codec.Test.IX47Shape.Chrysalis.Codec.Test.X47ShapeLink.Next.", depth) + "Chrysalis.Codec.Test.IX47Shape"),
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };
        _ = Assert.IsType<CborDecodeException>(failure);
        Assert.Equal(offset, failure.Offset);
        Assert.Equal(expected, failure.Expected);
        Assert.Equal(actual, failure.Actual);
        Assert.Equal(path, failure.TypePath);
        Assert.Equal($"CBOR {path} at byte {offset}: expected {expected}; actual {actual}.", failure.Message);
    }

    // The error and each exception it holds as an inner exception, outermost first.
    internal static List<Exception> InnerChain(Exception error)
    {
        List<Exception> chain = [];
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            chain.Add(current);
        }

        return chain;
    }

    // The error is one object: at most three exceptions on its inner chain, and the paths they hold add up to about one path.
    internal static void AssertBuiltOnce(CborDecodeException failure)
    {
        List<Exception> chain = InnerChain(failure);
        Assert.True(chain.Count <= 3, $"{chain.Count} exceptions on the inner chain");
        Assert.True(chain.OfType<CborDecodeException>().Sum(static typed => (long)typed.TypePath.Length) <= failure.TypePath.Length + 200L);
    }

    // A spine of 20 levels (a node whose first item is the deeper tree and whose second is a leaf) over a complete tree of height 11.
    internal static byte[] BushyTree()
    {
        byte[] leaf = [0xD8, 0x79, 0x80];
        byte[] node = [0xD8, 0x7A, 0x82];
        byte[] tree = leaf;
        for (int height = 0; height < 11; height++)
        {
            tree = [.. node, .. tree, .. tree];
        }

        for (int level = 0; level < 20; level++)
        {
            tree = [.. node, .. tree, .. leaf];
        }

        return tree;
    }

    private static object ReadAny(X47Malformed shape, byte[] bytes) => shape switch
    {
        X47Malformed.Chain => IX47Chain.Read(bytes, out _),
        X47Malformed.Self => X47Self.Read(bytes, out _),
        X47Malformed.ShapeUnion => IX47Shape.Read(bytes, out _),
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    private static string Levels(string level, int depth) => string.Concat(Enumerable.Repeat(level, depth));

    private static byte[] Repeated(ReadOnlySpan<byte> level, int depth, ReadOnlySpan<byte> end)
    {
        byte[] bytes = new byte[(level.Length * depth) + end.Length];
        for (int i = 0; i < depth; i++)
        {
            level.CopyTo(bytes.AsSpan(i * level.Length));
        }

        end.CopyTo(bytes.AsSpan(level.Length * depth));
        return bytes;
    }

    // A level is a two-item constructor 1 holding the deeper tree and a sibling leaf; the deeper tree is the left
    // item at even levels and the right item at odd ones, so the sibling comes after it at even levels and before it at odd ones.
    private static byte[] TreeBytes(int depth)
    {
        ReadOnlySpan<byte> node = [0xD8, 0x7A, 0x82];
        ReadOnlySpan<byte> leaf = [0xD8, 0x79, 0x80];
        byte[] bytes = new byte[(6 * depth) + 3];
        int position = 0;
        for (int level = 0; level < depth; level++)
        {
            node.CopyTo(bytes.AsSpan(position));
            position += node.Length;
            if (level % 2 == 1)
            {
                leaf.CopyTo(bytes.AsSpan(position));
                position += leaf.Length;
            }
        }

        leaf.CopyTo(bytes.AsSpan(position));
        position += leaf.Length;
        for (int level = depth - 1; level >= 0; level--)
        {
            if (level % 2 == 0)
            {
                leaf.CopyTo(bytes.AsSpan(position));
                position += leaf.Length;
            }
        }

        return bytes;
    }

    private static int WalkChain(byte[] bytes)
    {
        IX47Chain current = IX47Chain.Read(bytes, out int consumed);
        Assert.Equal(bytes.Length, consumed);
        Assert.Equal(bytes, CborSerializer.Serialize(current));
        int levels = 0;
        while (current is X47Link link)
        {
            current = link.Next;
            levels++;
        }

        Assert.True(current is X47End);
        return levels;
    }

    private static int WalkTree(byte[] bytes)
    {
        X47Tree current = X47Tree.Read(bytes, out int consumed);
        Assert.Equal(bytes.Length, consumed);
        Assert.Equal(bytes, CborSerializer.Serialize(current));
        int levels = 0;
        while (current.Value is X47Node node)
        {
            current = levels % 2 == 0 ? node.Left : node.Right;
            levels++;
        }

        Assert.True(current.Value is X47Leaf);
        return levels;
    }

    private static int WalkSelf(byte[] bytes)
    {
        X47Self current = X47Self.Read(bytes, out int consumed);
        Assert.Equal(bytes.Length, consumed);
        Assert.Equal(bytes, CborSerializer.Serialize(current));
        int levels = 0;
        while (current.Next is { } next)
        {
            current = next;
            levels++;
        }

        return levels;
    }

    private static int WalkBranch(byte[] bytes)
    {
        X47Branch current = X47Branch.Read(bytes, out int consumed);
        Assert.Equal(bytes.Length, consumed);
        Assert.Equal(bytes, CborSerializer.Serialize(current));
        int levels = 0;
        while (current is X47Fork fork)
        {
            current = levels % 2 == 0 ? fork.Left : fork.Right;
            levels++;
        }

        Assert.True(current is X47Bud);
        return levels;
    }
}
