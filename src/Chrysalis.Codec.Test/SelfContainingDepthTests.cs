using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;

namespace Chrysalis.Codec.Test;

// Types that contain themselves are read and written at the depth a maximum-size transaction can carry.
// The chain is the blueprint form; the tree is the `union` struct form; the self record has a field of its own type;
// the branch is a record union (an abstract record whose cases derive from it). Tree and branch share their bytes.
[CborSerializable, CborUnion]
public partial interface IChain : ICborType;

[CborSerializable, CborConstr(0)]
public partial record ChainLink([CborOrder(0)] IChain Next) : CborRecord, IChain;

[CborSerializable, CborConstr(1)]
public partial record ChainEnd() : CborRecord, IChain;

[CborSerializable, CborUnion]
public readonly partial union TreeUnion(TreeLeaf, TreeNode) : ICborType;

[CborSerializable, CborConstr(0)]
public partial record TreeLeaf() : CborRecord;

[CborSerializable, CborConstr(1)]
public partial record TreeNode([CborOrder(0)] TreeUnion Left, [CborOrder(1)] TreeUnion Right) : CborRecord;

[CborSerializable, CborList]
public partial record SelfRecord([CborOrder(0)] long Value, [CborOrder(1)] SelfRecord? Next) : CborRecord;

[CborSerializable, CborUnion]
public abstract partial record BranchUnion : CborRecord;

[CborSerializable, CborConstr(0)]
public partial record BranchBud() : BranchUnion;

[CborSerializable, CborConstr(1)]
public partial record BranchFork([CborOrder(0)] BranchUnion Left, [CborOrder(1)] BranchUnion Right) : BranchUnion;

// A union told apart by shape: two list cases of two items each, so its reader is the one that probes each case's shape.
// A level is `82 00` and the end `82 00 60`; the generator reads the two cases as overlapping (CHCB002), so no row reads a valid value of this union and the malformed rows end in `00`.
[CborSerializable, CborUnion]
public partial interface IShapeUnion : ICborType;

[CborSerializable, CborList]
public partial record ShapeUnionEnd([CborOrder(0)] long Value, [CborOrder(1)] string Name) : CborRecord, IShapeUnion;

[CborSerializable, CborList]
public partial record ShapeUnionLink([CborOrder(0)] long Value, [CborOrder(1)] IShapeUnion Next) : CborRecord, IShapeUnion;

public enum SelfContainingShape
{
    Chain,
    Tree,
    Self,
    Branch,
}

// The shapes whose reader reports a malformed innermost item: the chain, the self record and the union told apart by shape.
public enum MalformedInnermost
{
    Chain,
    Self,
    ShapeUnion,
}

// Each deep row is its own fact, so one filter selects one row: a row that overflows the stack ends the test host.
public class SelfContainingDepthTests
{
    [Fact]
    public void SmallStackChainRead() => SelfContainingShapes.AssertRead(SelfContainingShape.Chain, SelfContainingShapes.Small);

    [Fact]
    public void SmallStackTreeRead() => SelfContainingShapes.AssertRead(SelfContainingShape.Tree, SelfContainingShapes.Small);

    [Fact]
    public void SmallStackChainWrite() => SelfContainingShapes.AssertWrite(SelfContainingShape.Chain, SelfContainingShapes.Small);

    [Fact]
    public void SmallStackTreeWrite() => SelfContainingShapes.AssertWrite(SelfContainingShape.Tree, SelfContainingShapes.Small);

    [Fact]
    public void SmallStackSelfRead() => SelfContainingShapes.AssertRead(SelfContainingShape.Self, SelfContainingShapes.Small);

    [Fact]
    public void SmallStackSelfWrite() => SelfContainingShapes.AssertWrite(SelfContainingShape.Self, SelfContainingShapes.Small);

    [Fact]
    public void SmallStackBranchRead() => SelfContainingShapes.AssertRead(SelfContainingShape.Branch, SelfContainingShapes.Small);

    [Fact]
    public void DefaultStackChainRead() => SelfContainingShapes.AssertRead(SelfContainingShape.Chain, SelfContainingShapes.Default);

    [Fact]
    public void DefaultStackTreeRead() => SelfContainingShapes.AssertRead(SelfContainingShape.Tree, SelfContainingShapes.Default);

    [Fact]
    public void DefaultStackChainWrite() => SelfContainingShapes.AssertWrite(SelfContainingShape.Chain, SelfContainingShapes.Default);

    [Fact]
    public void DefaultStackTreeWrite() => SelfContainingShapes.AssertWrite(SelfContainingShape.Tree, SelfContainingShapes.Default);

    [Fact]
    public void DefaultStackSelfRead() => SelfContainingShapes.AssertRead(SelfContainingShape.Self, SelfContainingShapes.Default);

    [Fact]
    public void DefaultStackSelfWrite() => SelfContainingShapes.AssertWrite(SelfContainingShape.Self, SelfContainingShapes.Default);

    [Fact]
    public void DefaultStackBranchRead() => SelfContainingShapes.AssertRead(SelfContainingShape.Branch, SelfContainingShapes.Default);
}

// The same four shapes where the base holds: the types, the byte builders and the walkers are right.
public class SelfContainingShapeTests
{
    [Theory]
    [InlineData(SelfContainingShape.Chain, SelfContainingShapes.Small)]
    [InlineData(SelfContainingShape.Tree, SelfContainingShapes.Small)]
    [InlineData(SelfContainingShape.Self, SelfContainingShapes.Small)]
    [InlineData(SelfContainingShape.Branch, SelfContainingShapes.Small)]
    [InlineData(SelfContainingShape.Chain, SelfContainingShapes.Default)]
    [InlineData(SelfContainingShape.Tree, SelfContainingShapes.Default)]
    [InlineData(SelfContainingShape.Self, SelfContainingShapes.Default)]
    [InlineData(SelfContainingShape.Branch, SelfContainingShapes.Default)]
    public void ShapeAtDepthEightReadsWalksWritesAndRoundTrips(SelfContainingShape shape, int stackBytes) =>
        SelfContainingShapes.AssertRoundTrip(shape, 8, stackBytes);

    [Theory]
    [InlineData(SelfContainingShape.Chain)]
    [InlineData(SelfContainingShape.Tree)]
    [InlineData(SelfContainingShape.Self)]
    public void ShapeAtDepth256ReadsAndWritesOnASmallStack(SelfContainingShape shape) =>
        SelfContainingShapes.AssertRoundTrip(shape, 256, SelfContainingShapes.Small);

    // The error for a malformed innermost item, at depth 8, with the values it has always had.
    [Theory]
    [InlineData(MalformedInnermost.Chain)]
    [InlineData(MalformedInnermost.Self)]
    [InlineData(MalformedInnermost.ShapeUnion)]
    public void CE_AMalformedInnermostItemAtDepthEightIsReportedWithTheseValues(MalformedInnermost shape) =>
        SelfContainingShapes.AssertFailure(SelfContainingShapes.Failure(shape, 8, SelfContainingShapes.Small), shape, 8);
}

// The helper that generated code calls when the stack runs low, and the error a malformed innermost item gives at depth.
public class FreshStackTests(ITestOutputHelper output)
{
    private static readonly byte[] Three = [1, 2, 3];

    [Fact]
    public void ReadReturnsTheValueAndTheCountFromAnotherThread()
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
    public void AnExceptionOfTheWorkArrivesAsTheSameObject()
    {
        InvalidOperationException error = new("x47");
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => CborFreshStackWire.Read<int>((_, out consumed) =>
        {
            consumed = 0;
            throw error;
        }, Three, out _)));
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => CborFreshStackWire.Write((_, _) => throw error, new ArrayBufferWriter<byte>(), 1)));
    }

    [Fact]
    public void WriteWritesTheBytesOfTheWorkIntoTheCallersBuffer()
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
    public void AThreadHopsOnlyWhenItsStackRunsLow() => SelfContainingShapes.OnStack(SelfContainingShapes.Small, () =>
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
        CborDecodeException deep = SelfContainingShapes.Failure(MalformedInnermost.Chain, 5_460, SelfContainingShapes.Small);
        SelfContainingShapes.AssertBuiltOnce(deep);
        SelfContainingShapes.AssertFailure(deep, MalformedInnermost.Chain, 5_460);
        Assert.Equal(185_738, deep.Message.Length);
    }

    // A record that holds its own type reports an error in that field once, whatever the depth; the same values as at depth 8.
    [Fact]
    public void E2_AMalformedSelfRecordIsReportedOnceWithTheValuesOfDepthEight()
    {
        CborDecodeException deep = SelfContainingShapes.Failure(MalformedInnermost.Self, 8_191, SelfContainingShapes.Small);
        SelfContainingShapes.AssertBuiltOnce(deep);
        SelfContainingShapes.AssertFailure(deep, MalformedInnermost.Self, 8_191);
    }

    // A union told apart by shape adds a level in two places, the field and the union: 8,190 levels, still one error.
    [Fact]
    public void E3_AMalformedShapeUnionIsReportedOnceAtTheMaximumDepth()
    {
        CborDecodeException deep = SelfContainingShapes.Failure(MalformedInnermost.ShapeUnion, 8_190, SelfContainingShapes.Small);
        SelfContainingShapes.AssertBuiltOnce(deep);
        SelfContainingShapes.AssertFailure(deep, MalformedInnermost.ShapeUnion, 8_190);
    }

    // On a 256 KB thread a stack-low check leaves about 128 KB; reporting a malformed chain 300 levels deep has to fit in it.
    [Fact]
    public void E4_AMalformedChainIsReportedOnASmallThread()
    {
        CborDecodeException deep = SelfContainingShapes.Failure(MalformedInnermost.Chain, 300, SelfContainingShapes.Tiny);
        SelfContainingShapes.AssertBuiltOnce(deep);
        SelfContainingShapes.AssertFailure(deep, MalformedInnermost.Chain, 300);
    }

    // A guard, not the proof of the hop rule (AReadOfTheBushyTreeStaysOnItsThread is): a valid 12 KB tree that is bushy from its 20th level down is read in well under 20 ms.
    // The fastest of 20 warm reads goes to the test output; a time bound that separated the two states would be flaky on a loaded machine.
    [Fact]
    public void ABushyTreeIsReadInUnder20Milliseconds()
    {
        byte[] bytes = SelfContainingShapes.BushyTree();
        Assert.Equal(12_405, bytes.Length);
        double fastest = double.MaxValue;
        SelfContainingShapes.OnStack(SelfContainingShapes.Small, () =>
        {
            _ = TreeUnion.Read(bytes, out int warm);
            Assert.Equal(12_405, warm);
            for (int run = 0; run < 20; run++)
            {
                long start = Stopwatch.GetTimestamp();
                _ = TreeUnion.Read(bytes, out int consumed);
                fastest = Math.Min(fastest, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                Assert.Equal(12_405, consumed);
            }
        });

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Fastest of 20 reads: {fastest:F3} ms"));
        Assert.True(fastest < 20, string.Create(CultureInfo.InvariantCulture, $"the fastest of 20 reads took {fastest:F3} ms"));
    }

    // The proof that the bushy tree is read without a hop: the same tree with the last leaf of its complete tree malformed, read on a 1.5 MB thread.
    // An exception that crosses a hop is thrown again on the calling thread, and its stack trace gains a "--- End of stack trace from previous location ---"
    // line for each crossing. None of the exceptions of this read has one, because every node was read on the thread of its parent.
    [Fact]
    public void AReadOfTheBushyTreeStaysOnItsThread()
    {
        byte[] bytes = SelfContainingShapes.BushyTree();
        bytes[12_342] = 0x01;
        Exception? error = null;
        SelfContainingShapes.OnStack(SelfContainingShapes.Small, () => error = Assert.ThrowsAny<CborDecodeException>(() => TreeUnion.Read(bytes, out _)));
        Assert.NotNull(error);
        Assert.Equal(0, SelfContainingShapes.InnerChain(error).Sum(static each => (each.StackTrace ?? string.Empty).Split("--- End of stack trace from previous location ---").Length - 1));
    }
}

// What a generated reader's filter does with an error that already holds a typed error: it adds its own level and lets the error go on.
public class ErrorContextTests
{
    // A reader above a wrapper adds its field's path, and the position of that field, to the wrapper itself.
    [Fact]
    public void AWrapperTakesTheLevelOfTheReaderAboveItInPlace()
    {
        CborDecodeException cause = new(0, "B", "x", "y");
        CborDecodeException wrapper = new(5, "A.B", "x", "y", cause);

        Assert.False(CborError.ShouldWrapReader(wrapper, 7, "D.f"));

        AssertAt(wrapper, "D.f.A.B", 12);
        Assert.Equal("CBOR D.f.A.B at byte 12: expected x; actual y.", wrapper.Message);
        Assert.Same(cause, wrapper.InnerException);
        AssertAt(cause, "B", 0);
    }

    // An error that is not yet a wrapper is left to the handler, which wraps it, and nothing about it changes.
    [Fact]
    public void AnErrorThatIsNotAWrapperIsLeftToTheHandlerUnchanged()
    {
        AssertLeft(new CborDecodeException(3, "A", "x", "y"), "A", 3);
        AssertLeft(new CborDecodeException(3, "A", "x", "y", new FormatException("raw")), "A", 3);
        AssertLeft(CborError.DecodeTag("A", "x", 7), "A", 0);
        AssertLeft(new CborDecodeException("custom"), "unknown", -1);
    }

    // A level that is a prefix of the path at the start, or the path itself at any position, adds nothing; a new level adds its path and its position.
    [Fact]
    public void AWrapperTakesALevelOnlyWhenTheLevelIsNew()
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
    public void AValidationWrapperKeepsItsTypeAndItsMissingOffset()
    {
        CborDecodeException cause = new(0, "B", "x", "y");
        CborValidationException wrapper = new(-1, "A.B", "x", "y", cause);

        Assert.False(CborError.ShouldWrapReader(wrapper, 7, "D.f"));

        AssertAt(wrapper, "D.f.A.B", -1);
        Assert.Same(cause, wrapper.InnerException);
    }

    // The filter of a union told apart by shape wraps SAIB's error, lets a wrapper take its level in place, and leaves any other exception alone.
    [Fact]
    public void TheUnionFilterWrapsOnlyWhatIsNotYetAWrapper()
    {
        CborDecodeException wrapper = new(5, "A.B", "x", "y", new CborDecodeException(0, "B", "x", "y"));

        Assert.True(CborError.ShouldWrap(new SAIB.Cbor.CborException("raw"), "U"));
        Assert.False(CborError.ShouldWrap(wrapper, "U"));
        AssertAt(wrapper, "U.A.B", 5);
        Assert.False(CborError.ShouldWrap(new InvalidOperationException(), "U"));
    }

    private static void Pass(CborDecodeException error, string path, int itemStart) =>
        Assert.False(CborError.ShouldWrapReader(error, itemStart, path));

    private static void AssertLeft(Exception error, string path, int offset)
    {
        CborDecodeException typed = Assert.IsAssignableFrom<CborDecodeException>(error);
        Assert.True(CborError.ShouldWrapReader(typed, 5, "D.f"));
        AssertAt(typed, path, offset);
    }

    private static void AssertAt(CborDecodeException error, string path, int offset)
    {
        Assert.Equal(path, error.TypePath);
        Assert.Equal(offset, error.Offset);
    }
}

// Byte builders, value builders, walkers and the thread helper. Every loop is plain iteration; none of it recurses.
internal static class SelfContainingShapes
{
    // 1.5 MB is what a new secondary thread gets on macOS and Windows; zero asks for the runtime default (8 MB on Linux).
    internal const int Small = 1_572_864;
    internal const int Default = 0;
    // A 256 KB thread: a stack-low check leaves about half of it.
    internal const int Tiny = 262_144;

    // Mainnet maxTxSize is 16,384 bytes: a chain level is 3 bytes and its leaf 3, a tree level 6 and its leaf 3,
    // a self-record level 2 and its end 2.
    internal static int DepthOf(SelfContainingShape shape) => shape switch
    {
        SelfContainingShape.Chain => 5_460,
        SelfContainingShape.Tree or SelfContainingShape.Branch => 2_730,
        SelfContainingShape.Self => 8_191,
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    internal static void AssertRead(SelfContainingShape shape, int stackBytes)
    {
        int depth = DepthOf(shape);
        byte[] bytes = Bytes(shape, depth);
        OnStack(stackBytes, () => Assert.Equal(depth, ReadAndWalk(shape, bytes)));
    }

    internal static void AssertWrite(SelfContainingShape shape, int stackBytes)
    {
        int depth = DepthOf(shape);
        byte[] expected = Bytes(shape, depth);
        OnStack(stackBytes, () => Assert.Equal(expected, Written(shape, depth)));
    }

    internal static void AssertRoundTrip(SelfContainingShape shape, int depth, int stackBytes)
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

    internal static byte[] Bytes(SelfContainingShape shape, int depth) => shape switch
    {
        SelfContainingShape.Chain => Repeated([0xD8, 0x79, 0x81], depth, [0xD8, 0x7A, 0x80]),
        SelfContainingShape.Self => Repeated([0x82, 0x00], depth, [0x81, 0x00]),
        SelfContainingShape.Tree or SelfContainingShape.Branch => TreeBytes(depth),
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    // Reads the bytes with the type's own reader, counts the levels by a loop, and checks the consumed length and the preserved bytes.
    internal static int ReadAndWalk(SelfContainingShape shape, byte[] bytes) => shape switch
    {
        SelfContainingShape.Chain => WalkChain(bytes),
        SelfContainingShape.Tree => WalkTree(bytes),
        SelfContainingShape.Self => WalkSelf(bytes),
        SelfContainingShape.Branch => WalkBranch(bytes),
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    // Builds the value in code, with no preserved bytes, and writes it with the type's own writer.
    internal static byte[] Written(SelfContainingShape shape, int depth)
    {
        ArrayBufferWriter<byte> output = new();
        switch (shape)
        {
            case SelfContainingShape.Chain:
                IChain chain = new ChainEnd();
                for (int level = 0; level < depth; level++)
                {
                    chain = new ChainLink(chain);
                }

                IChain.Write(output, chain);
                break;
            case SelfContainingShape.Tree:
                TreeUnion tree = new(new TreeLeaf());
                for (int level = depth - 1; level >= 0; level--)
                {
                    TreeUnion sibling = new(new TreeLeaf());
                    tree = new(level % 2 == 0 ? new TreeNode(tree, sibling) : new TreeNode(sibling, tree));
                }

                TreeUnion.Write(output, tree);
                break;
            case SelfContainingShape.Self:
                SelfRecord self = new(0, null);
                for (int level = 0; level < depth; level++)
                {
                    self = new(0, self);
                }

                SelfRecord.Write(output, self);
                break;
            case SelfContainingShape.Branch:
                BranchUnion branch = new BranchBud();
                for (int level = depth - 1; level >= 0; level--)
                {
                    branch = level % 2 == 0 ? new BranchFork(branch, new BranchBud()) : new BranchFork(new BranchBud(), branch);
                }

                BranchUnion.Write(output, branch);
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
    internal static CborDecodeException Failure(MalformedInnermost shape, int depth, int stackBytes)
    {
        byte[] bytes = shape switch
        {
            MalformedInnermost.Chain => Repeated([0xD8, 0x79, 0x81], depth, [0x00]),
            MalformedInnermost.Self => Repeated([0x82, 0x00], depth, [0x60]),
            MalformedInnermost.ShapeUnion => Repeated([0x82, 0x00], depth, [0x00]),
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };
        CborDecodeException? failure = null;
        OnStack(stackBytes, () => failure = Assert.ThrowsAny<CborDecodeException>(() => ReadAny(shape, bytes)));
        Assert.NotNull(failure);
        return failure;
    }

    // The values such an error has always had, as literals: the chain names its union once at the bottom and each level's field above it, three bytes a level;
    // the self record keeps the error of its innermost field whatever the depth; the shape union adds a field and a union level, two bytes a level.
    internal static void AssertFailure(CborDecodeException failure, MalformedInnermost shape, int depth)
    {
        (int offset, string expected, string actual, string path) = shape switch
        {
            MalformedInnermost.Chain => (3 * depth, "semantic tag", "unsigned integer", Levels("Chrysalis.Codec.Test.ChainLink.Next.", depth) + "Chrysalis.Codec.Test.IChain"),
            MalformedInnermost.Self => (3, "array", "text string", "Chrysalis.Codec.Test.SelfRecord.Next"),
            MalformedInnermost.ShapeUnion => (2 * depth, "registered union shape", "unsigned integer",
                Levels("Chrysalis.Codec.Test.IShapeUnion.Chrysalis.Codec.Test.ShapeUnionLink.Next.", depth) + "Chrysalis.Codec.Test.IShapeUnion"),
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

    private static object ReadAny(MalformedInnermost shape, byte[] bytes) => shape switch
    {
        MalformedInnermost.Chain => IChain.Read(bytes, out _),
        MalformedInnermost.Self => SelfRecord.Read(bytes, out _),
        MalformedInnermost.ShapeUnion => IShapeUnion.Read(bytes, out _),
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
        IChain current = IChain.Read(bytes, out int consumed);
        Assert.Equal(bytes.Length, consumed);
        Assert.Equal(bytes, CborSerializer.Serialize(current));
        int levels = 0;
        while (current is ChainLink link)
        {
            current = link.Next;
            levels++;
        }

        Assert.True(current is ChainEnd);
        return levels;
    }

    private static int WalkTree(byte[] bytes)
    {
        TreeUnion current = TreeUnion.Read(bytes, out int consumed);
        Assert.Equal(bytes.Length, consumed);
        Assert.Equal(bytes, CborSerializer.Serialize(current));
        int levels = 0;
        while (current.Value is TreeNode node)
        {
            current = levels % 2 == 0 ? node.Left : node.Right;
            levels++;
        }

        Assert.True(current.Value is TreeLeaf);
        return levels;
    }

    private static int WalkSelf(byte[] bytes)
    {
        SelfRecord current = SelfRecord.Read(bytes, out int consumed);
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
        BranchUnion current = BranchUnion.Read(bytes, out int consumed);
        Assert.Equal(bytes.Length, consumed);
        Assert.Equal(bytes, CborSerializer.Serialize(current));
        int levels = 0;
        while (current is BranchFork fork)
        {
            current = levels % 2 == 0 ? fork.Left : fork.Right;
            levels++;
        }

        Assert.True(current is BranchBud);
        return levels;
    }
}
