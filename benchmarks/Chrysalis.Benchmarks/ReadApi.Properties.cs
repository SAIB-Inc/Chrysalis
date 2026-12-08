using Chrysalis.Codec;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Benchmarks;

/// <summary>
/// The codec's read API as this project uses it, for a codec tree whose accessors are properties (this tree and the ones after it).
/// The project compiles this file or <c>ReadApi.Methods.cs</c>, by the tree it is built against; the two have the same members.
/// </summary>
public static class ReadApi
{
    /// <summary>Reads every input of every transaction body of a block.</summary>
    /// <param name="block">The block.</param>
    /// <returns>A sum over the inputs, so that no read is dead code.</returns>
    public static ulong SumBlockInputs(Block block)
    {
        ulong total = 0;
        foreach (TransactionBody body in block.TransactionBodies)
        {
            foreach (TransactionInput input in body.Inputs) { total += input.TransactionId is { } id && id.Equals(id) ? input.Index + 32 : input.Index; }
        }
        return total;
    }

    /// <summary>Reads every input of the body of a transaction.</summary>
    /// <param name="transaction">The transaction.</param>
    /// <returns>A sum over the inputs, so that no read is dead code.</returns>
    public static ulong SumTransactionInputs(PostMaryTransaction transaction)
    {
        ulong n = 0;
        foreach (TransactionInput i in transaction.Body.Inputs) { n += i.TransactionId is { } id && id.Equals(id) ? i.Index + 32 : i.Index; }
        return n;
    }

    /// <summary>Gets the slot of a block.</summary>
    /// <param name="block">The block.</param>
    /// <returns>The absolute slot.</returns>
    public static ulong Slot(Block block) => block.Slot;

    /// <summary>Gets the header of a block (Shelley and later).</summary>
    /// <param name="block">The block.</param>
    /// <returns>The block header.</returns>
    public static BlockHeader HeaderOf(Block block) => block.Header;

    /// <summary>Gets the lower-case hex text of the hash of a block's header.</summary>
    /// <param name="block">The block.</param>
    /// <returns>The hash text.</returns>
    public static string HeaderHashText(Block block) => block.Header.Hash.ToString();

    /// <summary>Gets the slot of a header body.</summary>
    /// <param name="body">The header body.</param>
    /// <returns>The slot.</returns>
    public static ulong Slot(BlockHeaderBody body) => body.Slot;

    /// <summary>Gets the block number of a header body.</summary>
    /// <param name="body">The header body.</param>
    /// <returns>The block number.</returns>
    public static ulong BlockNumber(BlockHeaderBody body) => body.BlockNumber;

    /// <summary>Gets the block body size of a header body.</summary>
    /// <param name="body">The header body.</param>
    /// <returns>The size in bytes.</returns>
    public static ulong BlockBodySize(BlockHeaderBody body) => body.BlockBodySize;
}
