using System.Runtime.ExceptionServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Test;

public class PlutusDataDepthTests
{
    // Mainnet maxTxSize is 16,384 bytes (Shelley genesis); the smallest PlutusData level is 1 byte (0x81)
    // and the smallest leaf is 1 byte (0x00), so 16,383 levels is the deepest PlutusData a transaction can carry.
    internal const int Depth = 16_383;

    // Every shape checks read, write, size, compare, ToString and one lazy child step at Depth;
    // only the map row walks all 16,383 levels because the lazy walk is O(Depth^2).
    [Theory]
    [InlineData("81", "", false)]
    [InlineData("9f", "ff", false)]
    [InlineData("d87981", "", false)]
    [InlineData("a100", "", true)]
    public void DeepDataDecodesWritesSizesComparesAndWalks(string open, string close, bool walk)
    {
        byte[] bytes = Nest(open, close, "00", Depth);

        OnDefaultStack(() =>
        {
            PlutusData root = CborSerializer.Deserialize<PlutusData>(bytes);
            Assert.Equal(bytes, CborSerializer.Serialize(root));
            Assert.Equal(bytes.Length, CborSerializer.GetEncodedLength(root));

            PlutusData again = CborSerializer.Deserialize<PlutusData>(bytes);
            Assert.True(root.Equals(again));
            Assert.Equal(root.GetHashCode(), again.GetHashCode());
            _ = root.Equals(CborSerializer.Deserialize<PlutusData>(bytes.ToArray()));

            Assert.False(string.IsNullOrEmpty(root.ToString()));

            if (!walk)
            {
                _ = Assert.NotNull(Child(root));
                return;
            }

            PlutusData current = root;
            int levels = 0;
            while (Child(current) is { } next)
            {
                current = next;
                levels++;
            }

            Assert.Equal(Depth, levels);
            PlutusUint64 leaf = Assert.IsType<PlutusUint64>(current.Value);
            Assert.Equal(0UL, leaf.Value);
        });
    }

    [Fact]
    public void DeepBuiltListWritesTheSameBytes()
    {
        byte[] expected = Nest("81", "", "00", Depth);

        OnDefaultStack(() =>
        {
            PlutusData built = PlutusUint64.Create(0);
            for (int i = 0; i < Depth; i++)
            {
                built = PlutusList.Create(CborList.Create([built]));
            }

            Assert.Equal(expected, CborSerializer.Serialize(built));
            Assert.Equal(expected.Length, CborSerializer.GetEncodedLength(built));
        });
    }

    [Fact]
    public void DeepDatumInAWitnessSetDecodes()
    {
        byte[] datum = Nest("81", "", "00", Depth);
        byte[] witnessSet = [0xA1, 0x04, 0x81, .. datum];

        OnDefaultStack(() =>
        {
            TransactionWitnessSet set = CborSerializer.Deserialize<TransactionWitnessSet>(witnessSet);
            IEnumerable<PlutusData>? dataSet = set.PlutusDataSet;
            Assert.NotNull(dataSet);
            PlutusData only = Assert.Single(dataSet);
            Assert.True(only.Raw.Span.SequenceEqual(datum));
        });
    }

    internal static byte[] Nest(string open, string close, string leaf, int depth) =>
        [
            .. Enumerable.Repeat(Convert.FromHexString(open), depth).SelectMany(level => level),
            .. Convert.FromHexString(leaf),
            .. Enumerable.Repeat(Convert.FromHexString(close), depth).SelectMany(level => level),
        ];

    private static PlutusData? Child(PlutusData node) =>
        node switch
        {
            PlutusList list => Only(list.Value),
            PlutusConstr constr => Only(constr.Fields),
            PlutusMap map => map.Value[0].Value,
            _ => null,
        };

    private static PlutusData Only(CborList<PlutusData> items)
    {
        PlutusData? found = null;
        foreach (PlutusData item in items)
        {
            Assert.Null(found);
            found = item;
        }

        return Assert.NotNull(found);
    }

    // Runs on a fresh Thread of the runtime's default stack size so the test runner thread cannot mask overflow.
    // Kept local because Chrysalis.Codec.Test cannot reference Chrysalis.Tx.Test.
    private static void OnDefaultStack(Action run)
    {
        ExceptionDispatchInfo? error = null;
        Thread thread = new(() =>
        {
            try
            {
                run();
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.Start();
        thread.Join();
        error?.Throw();
    }
}

[CollectionDefinition("CBOR MaxDepth", DisableParallelization = true)]
public class MaxDepthIsolation;

// MaxDepth is process-wide, so these tests must not run alongside unrelated decodes.
[Collection("CBOR MaxDepth")]
public sealed class MaxDepthTests : IDisposable
{
    private static readonly byte[] Deep = PlutusDataDepthTests.Nest("81", "", "00", 10_000);
    private static readonly byte[] DeepTransaction = [0x84, 0xA3, 0x00, 0x80, 0x01, 0x80, 0x02, 0x00, 0xA1, 0x04, 0x81, .. Deep, 0xF5, 0xF6];

    [Theory]
    [InlineData("PlutusData", 10_000, "unsigned integer")]
    [InlineData("Transaction", 10_008, "array")]
    [InlineData("Chain", 15_000, "semantic tag")]
    public void MaxDepthRefusesADeeperItemCleanly(string row, int offset, string actual)
    {
        CborSerializer.MaxDepth = 9999;
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => _ = row switch
        {
            "PlutusData" => (ICborType)CborSerializer.Deserialize<PlutusData>(Deep),
            "Transaction" => Transaction.Read(DeepTransaction, Era.Conway),
            _ => CborSerializer.Deserialize<IChain>(SelfContainingShapes.Bytes(SelfContainingShape.Chain, SelfContainingShapes.DepthOf(SelfContainingShape.Chain)))
        });
        bool transaction = row == nameof(Transaction);
        Assert.Equal((offset, "well-formed item at most 9999 levels deep", actual, transaction ? row : null),
            (error.Offset, error.Expected, error.Actual, transaction ? error.TypePath : null));
    }

    [Fact]
    public void MaxDepthDefaultStillAcceptsValidDepth()
    {
        Assert.Equal(0, CborSerializer.MaxDepth);
        Assert.True(Deep.AsSpan().SequenceEqual(CborSerializer.Deserialize<PlutusData>(Deep).Raw.Span));
        Assert.True(DeepTransaction.AsSpan().SequenceEqual(Transaction.Read(DeepTransaction, Era.Conway).Raw.Span));
        CborSerializer.MaxDepth = 10_000;
        Assert.True(Deep.AsSpan().SequenceEqual(CborSerializer.Deserialize<PlutusData>(Deep).Raw.Span));
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => CborSerializer.MaxDepth = -1);
    }

    public void Dispose() => CborSerializer.MaxDepth = 0;
}
