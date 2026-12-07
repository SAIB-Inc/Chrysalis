using System.Buffers;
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

public enum X47Shape
{
    Chain,
    Tree,
    Self,
    Branch,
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
}

// The helper that generated code calls when the stack runs low, and the error a malformed innermost item gives at depth.
public class X47FreshStackTests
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
        ArrayBufferWriter<byte> output = new();
        CborFreshStackWire.Write((target, value) =>
        {
            Span<byte> span = target.GetSpan(2);
            span[0] = (byte)value;
            span[1] = 9;
            target.Advance(2);
        }, output, 7);

        byte[] expected = [7, 9];
        Assert.Equal(expected, output.WrittenSpan.ToArray());
    }

    // A thread asks to hop once it has used more than 48 KB since its first guarded call, however much stack it has left.
    [Fact]
    public void H5_AThreadHopsAfterTheBudgetSinceItsFirstGuardedCall() => X47Shapes.OnStack(X47Shapes.Small, () =>
    {
        Assert.False(CborFreshStackWire.ShouldHop());
        Assert.False(Below(30, CborFreshStackWire.ShouldHop));
        Assert.True(Below(70, CborFreshStackWire.ShouldHop));
        Assert.True(Below(70, CborFreshStackWire.ShouldHop));
    });

    // A thread that is reused starts its next read from another place: the first thread is the control, a fresh thread whose first call stands deep.
    // On the second, a first call that stands deeper than the last one only adds a hop;
    // a first call that stands higher starts afresh; neither takes away a hop the budget asks for.
    [Fact]
    public void H6_AStaleFirstCallOnAReusedThreadOnlyAddsHops()
    {
        X47Shapes.OnStack(X47Shapes.Small, () => Assert.False(Below(100, CborFreshStackWire.ShouldHop)));

        X47Shapes.OnStack(X47Shapes.Small, () =>
        {
            Assert.False(CborFreshStackWire.ShouldHop());
            Assert.True(Below(100, CborFreshStackWire.ShouldHop));
            Assert.True(Below(70, CborFreshStackWire.ShouldHop));
        });

        X47Shapes.OnStack(X47Shapes.Small, () =>
        {
            Assert.False(Below(100, CborFreshStackWire.ShouldHop));
            Assert.False(CborFreshStackWire.ShouldHop());
            Assert.False(Below(30, CborFreshStackWire.ShouldHop));
            Assert.True(Below(70, CborFreshStackWire.ShouldHop));
        });
    }

    // Asks from about the given number of kilobytes below the caller.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Below(int kilobytes, Func<bool> ask)
    {
        if (kilobytes == 0)
        {
            return ask();
        }

        Span<byte> pad = stackalloc byte[1024];
        pad.Fill((byte)kilobytes);
        bool answer = Below(kilobytes - 1, ask);
        return answer || pad[512] == 0;
    }

    // The innermost item is an integer where a chain item belongs: the error names the same expectation at depth 8 and at 5,460,
    // and its offset is the position of that item, three bytes a level.
    [Fact]
    public void E1_AMalformedInnermostItemFailsTheSameWayAtDepthEightAndAtTheMaximum()
    {
        CborDecodeException shallow = X47Shapes.ChainFailure(8);
        CborDecodeException deep = X47Shapes.ChainFailure(5_460);
        Assert.Equal(shallow.GetType(), deep.GetType());
        Assert.Equal(shallow.Expected, deep.Expected);
        Assert.Equal(shallow.Actual, deep.Actual);
        Assert.Equal(3 * 8, shallow.Offset);
        Assert.Equal(3 * 5_460, deep.Offset);
    }
}

// Byte builders, value builders, walkers and the thread helper. Every loop is plain iteration; none of it recurses.
internal static class X47Shapes
{
    // 1.5 MB is what a new secondary thread gets on macOS and Windows; zero asks for the runtime default (8 MB on Linux).
    internal const int Small = 1_572_864;
    internal const int Default = 0;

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

    // A chain of the given depth whose innermost item is an integer, read on a 1.5 MB thread; the decode error it gives.
    internal static CborDecodeException ChainFailure(int depth)
    {
        byte[] bytes = Repeated([0xD8, 0x79, 0x81], depth, [0x00]);
        CborDecodeException? failure = null;
        OnStack(Small, () => failure = Assert.ThrowsAny<CborDecodeException>(() => IX47Chain.Read(bytes, out _)));
        Assert.NotNull(failure);
        return failure;
    }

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
