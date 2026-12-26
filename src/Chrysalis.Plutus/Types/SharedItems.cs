using System.Collections.Immutable;

namespace Chrysalis.Plutus.Types;

// The currencies of a Value, or the tokens of one currency, in order: an array when they were read or built in code, a balanced tree once
// insertCoin or dropPolicies has changed them. A changed tree shares all but the path to the change with the one before it, as plutus's maps
// do, so once the tree is made a change takes what the depth it is charged for says: a frozen node is copied, never changed, so the tree before stays as it was
// (dotnet/runtime v11.0.0, ImmutableList_1.Node.cs:1269-1278, :1451-1554). Each form is made from the other when it is first asked for, and kept.
internal sealed class SharedItems<T>(ImmutableArray<T> items) where T : class
{
    private ImmutableArray<T> _array = items;
    private ImmutableList<T>? _tree;

    internal SharedItems(ImmutableList<T> tree) : this(default(ImmutableArray<T>)) => _tree = tree;

    internal ImmutableArray<T> Array => _array is { IsDefault: false } array ? array : _array = InOneArray;

    // The items in one array, which this does not keep.
    internal ImmutableArray<T> InOneArray => _array is { IsDefault: false } array ? array : [.. _tree!];

    internal ImmutableList<T> Tree => _tree ??= [.. _array];

    internal int Count => _tree?.Count ?? _array.Length;

    internal T this[int index] => _array is { IsDefault: false } array ? array[index] : _tree![index];

    // The index of the item with this key, or the complement of the index where it belongs.
    internal int Find<TKey>(TKey key) where TKey : struct, IComparable<T>, IComparer<T> =>
        _array is { IsDefault: false } array ? array.AsSpan().BinarySearch(key) : _tree!.BinarySearch(null!, key);
}
