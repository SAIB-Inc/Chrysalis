// Contains code adapted from Blaze (Apache-2.0); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using System.Collections.Immutable;
using System.Numerics;
using Chrysalis.Plutus.Cek;

namespace Chrysalis.Plutus.Types;

/// <summary>
/// UplcData — the universal data encoding for Cardano smart contracts.
/// A recursive 5-variant type used for datums, redeemers, and script contexts.
/// Encoded as CBOR on-chain (spec Appendix B).
/// Two values are equal, and hash alike, when they hold the same data at any depth.
/// </summary>
public abstract record UplcData
{
    /// <summary>Reads one data item from its CBOR bytes, as the node reads a datum or a redeemer.</summary>
    /// <param name="data">The CBOR bytes of one data item, with nothing after it.</param>
    /// <returns>The data.</returns>
    /// <exception cref="InvalidOperationException">The bytes are not a data item the node reads, or bytes follow the item.</exception>
    public static UplcData FromCbor(ReadOnlyMemory<byte> data) => Cbor.CborReader.Decode(data);

    /// <summary>Writes the data as CBOR bytes, as the node's serialiseData does.</summary>
    /// <returns>The CBOR bytes.</returns>
    public byte[] ToCbor() => Cbor.CborWriter.Encode(this);

    private record struct PairCursor(UplcData A, UplcData B, int Index, int Count);

    private record struct Cursor(UplcData Container, int Index, int Count);

    // Iterative and depth first, as the CBOR reader and writer are: stops at the first difference without queueing siblings.
    private protected static bool ContentEquals(UplcData a, UplcData? b)
    {
        if (b is null || !SameNode(a, b, out int count))
        {
            return false;
        }

        if (count == 0)
        {
            return true;
        }

        PooledStack<PairCursor> open = new(16);
        try
        {
            open.Push(new(a, b, 0, count));
            while (open.Count > 0)
            {
                ref PairCursor top = ref open.Top;
                if (top.Index == top.Count)
                {
                    _ = open.Pop();
                    continue;
                }

                int index = top.Index++;
                UplcData left = DataItems.At(top.A, index);
                UplcData right = DataItems.At(top.B, index);
                if (!SameNode(left, right, out int childCount))
                {
                    return false;
                }

                if (childCount > 0)
                {
                    open.Push(new(left, right, 0, childCount));
                }
            }

            return true;
        }
        finally
        {
            open.Dispose();
        }
    }

    // Iterative and depth first, in the walk order of ContentEquals, so that equal data hashes alike at any depth.
    private protected static int ContentHash(UplcData data)
    {
        HashCode hash = new();
        int count = AddNode(ref hash, data);
        if (count == 0)
        {
            return hash.ToHashCode();
        }

        PooledStack<Cursor> open = new(16);
        try
        {
            open.Push(new(data, 0, count));
            while (open.Count > 0)
            {
                ref Cursor top = ref open.Top;
                if (top.Index == top.Count)
                {
                    _ = open.Pop();
                    continue;
                }

                UplcData child = DataItems.At(top.Container, top.Index++);
                int childCount = AddNode(ref hash, child);
                if (childCount > 0)
                {
                    open.Push(new(child, 0, childCount));
                }
            }

            return hash.ToHashCode();
        }
        finally
        {
            open.Dispose();
        }
    }

    private static bool SameNode(UplcData a, UplcData b, out int count)
    {
        count = 0;
        if (a.GetType() != b.GetType())
        {
            return false;
        }

        switch (a)
        {
            case UplcDataConstr ac:
                UplcDataConstr bc = (UplcDataConstr)b;
                count = DataItems.Count(ac);
                return ac.Tag == bc.Tag && count == DataItems.Count(bc);
            case UplcDataMap or UplcDataList:
                count = DataItems.Count(a);
                return count == DataItems.Count(b);
            case UplcDataInteger ai:
                return ai.Value == ((UplcDataInteger)b).Value;
            case UplcDataByteString abs:
                return abs.Value.Span.SequenceEqual(((UplcDataByteString)b).Value.Span);
            default:
                return false;
        }
    }

    // Adds one node's kind and own content, and returns how many children follow it.
    private static int AddNode(ref HashCode hash, UplcData node)
    {
        hash.Add(node.GetType());
        switch (node)
        {
            case UplcDataInteger integer:
                hash.Add(integer.Value);
                return 0;
            case UplcDataByteString bytes:
                hash.AddBytes(bytes.Value.Span);
                return 0;
            case UplcDataConstr constr:
                hash.Add(constr.Tag);
                break;
            default:
                break;
        }

        int count = DataItems.Count(node);
        hash.Add(count);
        return count;
    }
}

// The next three hold their items as an array when they were read or built in code, and as the list they were given when a builtin
// made them. Each form is made from the other when it is first asked for, and kept, so a builtin never copies the same items twice.
/// <summary>Constructor application: a tag index plus a list of fields.</summary>
public sealed record UplcDataConstr(BigInteger Tag, ImmutableArray<UplcData> Fields) : UplcData
{
    private ImmutableArray<UplcData> _fields = Fields;
    private ListConstant? _list;

    internal UplcDataConstr(BigInteger tag, ListConstant fields) : this(tag, default(ImmutableArray<UplcData>)) => _list = fields;

    public ImmutableArray<UplcData> Fields
    {
        get => _fields is { IsDefault: false } fields ? fields : _fields = InOneArray;
        init => (_fields, _list) = (value, null);
    }

    internal int Count => _list?.Count ?? _fields.Length;
    internal ListConstant List => _list ??= DataItems.Wrap(_fields);
    internal ImmutableArray<UplcData> InOneArray => _fields is { IsDefault: false } fields ? fields : _list is { } list ? DataItems.Unwrap(list) : default;

    public bool Equals(UplcDataConstr? other) => ContentEquals(this, other);

    public override int GetHashCode() => ContentHash(this);
}

/// <summary>An association list of key-value pairs.</summary>
public sealed record UplcDataMap(ImmutableArray<(UplcData Key, UplcData Value)> Entries) : UplcData
{
    private ImmutableArray<(UplcData Key, UplcData Value)> _entries = Entries;
    private ListConstant? _list;

    internal UplcDataMap(ListConstant entries) : this(default(ImmutableArray<(UplcData, UplcData)>)) => _list = entries;

    public ImmutableArray<(UplcData Key, UplcData Value)> Entries
    {
        get => _entries is { IsDefault: false } entries ? entries : _entries = InOneArray;
        init => (_entries, _list) = (value, null);
    }

    internal int Count => _list?.Count ?? _entries.Length;
    internal ListConstant List => _list ??= DataItems.Wrap(_entries);
    internal ImmutableArray<(UplcData Key, UplcData Value)> InOneArray => _entries is { IsDefault: false } entries ? entries : _list is { } list ? DataItems.UnwrapPairs(list) : default;

    public bool Equals(UplcDataMap? other) => ContentEquals(this, other);

    public override int GetHashCode() => ContentHash(this);
}

/// <summary>A list of data values.</summary>
public sealed record UplcDataList(ImmutableArray<UplcData> Values) : UplcData
{
    private ImmutableArray<UplcData> _values = Values;
    private ListConstant? _list;

    internal UplcDataList(ListConstant values) : this(default(ImmutableArray<UplcData>)) => _list = values;

    public ImmutableArray<UplcData> Values
    {
        get => _values is { IsDefault: false } values ? values : _values = InOneArray;
        init => (_values, _list) = (value, null);
    }

    internal int Count => _list?.Count ?? _values.Length;
    internal ListConstant List => _list ??= DataItems.Wrap(_values);
    internal ImmutableArray<UplcData> InOneArray => _values is { IsDefault: false } values ? values : _list is { } list ? DataItems.Unwrap(list) : default;

    public bool Equals(UplcDataList? other) => ContentEquals(this, other);

    public override int GetHashCode() => ContentHash(this);
}

/// <summary>An arbitrary-precision integer.</summary>
public sealed record UplcDataInteger(BigInteger Value) : UplcData;

/// <summary>A byte string.</summary>
public sealed record UplcDataByteString(ReadOnlyMemory<byte> Value) : UplcData
{
    public bool Equals(UplcDataByteString? other) => ContentEquals(this, other);

    public override int GetHashCode() => ContentHash(this);
}

/// <summary>Indexes a container's immediate children in walk order (list items, constr fields, or map key/value pairs).</summary>
internal static class DataItems
{
    internal static int Count(UplcData data) => data switch
    {
        UplcDataList list => list.Count,
        UplcDataConstr constr => constr.Count,
        UplcDataMap map => map.Count * 2,
        _ => 0
    };

    internal static UplcData At(UplcData data, int index) => data switch
    {
        UplcDataList list => list.Values[index],
        UplcDataConstr constr => constr.Fields[index],
        UplcDataMap map => (index & 1) == 0 ? map.Entries[index >> 1].Key : map.Entries[index >> 1].Value,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    internal static ListConstant Wrap(ImmutableArray<UplcData> items) =>
        new(ConstantType.PlutusData, ImmutableArray.CreateRange<UplcData, Constant>(items, static item => new DataConstant(item)));

    internal static ListConstant Wrap(ImmutableArray<(UplcData Key, UplcData Value)> entries) =>
        new(new PairType(ConstantType.PlutusData, ConstantType.PlutusData), ImmutableArray.CreateRange<(UplcData Key, UplcData Value), Constant>(entries, static entry =>
            new PairConstant(ConstantType.PlutusData, ConstantType.PlutusData, new DataConstant(entry.Key), new DataConstant(entry.Value))));

    internal static ImmutableArray<UplcData> Unwrap(ListConstant list) => ImmutableArray.CreateRange(list.InOneArray(), Data);

    internal static ImmutableArray<(UplcData Key, UplcData Value)> UnwrapPairs(ListConstant list) =>
        ImmutableArray.CreateRange(list.InOneArray(), static item => item is PairConstant pair ? (Data(pair.First), Data(pair.Second)) : throw NotData(item));

    // A list built by hand may hold items that are not of its type, which no builtin looks at.
    private static UplcData Data(Constant item) => item is DataConstant data ? data.Value : throw NotData(item);

    private static EvaluationException NotData(Constant item) => new($"expected data, got {item.GetType().Name}");
}
