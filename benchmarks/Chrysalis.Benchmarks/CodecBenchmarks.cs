using BenchmarkDotNet.Attributes;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Benchmarks;

/// <summary>Shows what it costs to decode, re-encode and read the inputs of one real Conway block and one real transaction.</summary>
[MemoryDiagnoser]
public class CodecBenchmarks
{
    private readonly byte[] blockBytes = Fixtures.Read("fixtures/block-00-139055739.cbor");
    private readonly byte[] transactionBytes = Fixtures.Read("fixtures/tx-000.cbor");
    private readonly BlockWithEra block;
    private readonly PostMaryTransaction transaction;

    public CodecBenchmarks()
    {
        block = CborSerializer.Deserialize<BlockWithEra>(blockBytes);
        transaction = CborSerializer.Deserialize<PostMaryTransaction>(transactionBytes);
    }

    [Benchmark] public BlockWithEra DecodeBlock() => CborSerializer.Deserialize<BlockWithEra>(blockBytes);

    [Benchmark] public byte[] ReencodeBlock() => CborSerializer.Serialize(block);

    [Benchmark]
    public ulong ReadBlockInputs()
    {
        ulong total = 0;
        foreach (TransactionBody body in block.Block.TransactionBodies)
        {
            foreach (TransactionInput input in body.Inputs)
            {
                total += input.Index;
            }
        }

        return total;
    }

    [Benchmark] public PostMaryTransaction DecodeTransaction() => CborSerializer.Deserialize<PostMaryTransaction>(transactionBytes);

    [Benchmark] public byte[] ReencodeTransaction() => CborSerializer.Serialize(transaction);

    [Benchmark]
    public ulong ReadTransactionInputs()
    {
        ulong total = 0;
        foreach (TransactionInput input in transaction.Body.Inputs)
        {
            total += input.Index;
        }

        return total;
    }
}
