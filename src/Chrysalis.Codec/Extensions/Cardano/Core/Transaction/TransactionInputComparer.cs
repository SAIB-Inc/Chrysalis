using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Codec;

/// <summary>Orders transaction inputs as the ledger does: by transaction id bytes, then by index as a number.</summary>
public sealed class TransactionInputComparer : IComparer<TransactionInput>
{
    /// <summary>The shared instance.</summary>
    public static readonly TransactionInputComparer Instance = new();

    private TransactionInputComparer() { }

    /// <inheritdoc/>
    public int Compare(TransactionInput x, TransactionInput y)
    {
        int order = x.TransactionId.CompareTo(y.TransactionId);
        return order == 0 ? x.Index.CompareTo(y.Index) : order;
    }
}
