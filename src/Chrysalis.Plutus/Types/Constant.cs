// Contains code adapted from Blaze (Apache-2.0); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using System.Collections.Immutable;
using System.Numerics;

namespace Chrysalis.Plutus.Types;

/// <summary>
/// A UPLC constant value. Represents all built-in types supported by Plutus Core.
/// Two constants are equal, and hash alike, when they have the same types and hold the same values at any depth.
/// A constant that takes an <see cref="ImmutableArray{T}"/> refuses a default one, an array that was never set and holds no list,
/// with an <see cref="ArgumentException"/>; an empty array is the list with no items.
/// </summary>
public abstract record Constant
{
    public abstract ConstantType ConstantType { get; }

    // A default ImmutableArray holds no list, not even an empty one, and its first read is a NullReferenceException.
    // A constant refuses one where it is made or set, so the machine never meets it.
    internal static ImmutableArray<T> NotDefault<T>(ImmutableArray<T> items, string parameter)
    {
        if (items.IsDefault)
        {
            throw new ArgumentException("The array is default, not empty; give [] for no items.", parameter);
        }

        return items;
    }

    private record struct PairCursor(Constant A, Constant B, int Index, int Count);

    private record struct Cursor(Constant Container, int Index, int Count);

    // Iterative and depth first, as the Flat value reader is: no list, array or pair depth can overflow the stack.
    // A child whose own types are the very parts of the type its container gives it, on both sides, has them proven
    // by its container's, so a deep value is compared in one pass.
    private protected static bool ContentEquals(Constant a, Constant? b)
    {
        if (b is null || !SameNode(a, b, typesProven: false, out int count))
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
                Constant left = ItemAt(top.A, index, out ConstantType leftType);
                Constant right = ItemAt(top.B, index, out ConstantType rightType);
                if (!SameNode(left, right, Follows(left, leftType) && Follows(right, rightType), out int childCount))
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

    // Iterative, in the walk order of ContentEquals. The type fields are left out: values that differ only there may hash alike.
    private protected static int ContentHash(Constant constant)
    {
        HashCode hash = new();
        int count = AddNode(ref hash, constant);
        if (count == 0)
        {
            return hash.ToHashCode();
        }

        PooledStack<Cursor> open = new(16);
        try
        {
            open.Push(new(constant, 0, count));
            while (open.Count > 0)
            {
                ref Cursor top = ref open.Top;
                if (top.Index == top.Count)
                {
                    _ = open.Pop();
                    continue;
                }

                Constant child = ItemAt(top.Container, top.Index++, out _);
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

    private protected static int BytesHash(ReadOnlySpan<byte> bytes)
    {
        HashCode hash = new();
        hash.AddBytes(bytes);
        return hash.ToHashCode();
    }

    private static bool SameNode(Constant a, Constant b, bool typesProven, out int count)
    {
        count = 0;
        if (a.GetType() != b.GetType())
        {
            return false;
        }

        switch (a)
        {
            case ListConstant al:
                ListConstant bl = (ListConstant)b;
                count = al.Count;
                return count == bl.Count && (typesProven || al.ItemType == bl.ItemType);
            case ArrayConstant aa:
                ArrayConstant ba = (ArrayConstant)b;
                count = aa.Values.Length;
                return count == ba.Values.Length && (typesProven || aa.ItemType == ba.ItemType);
            case PairConstant ap:
                PairConstant bp = (PairConstant)b;
                count = 2;
                return typesProven || (ap.FstType == bp.FstType && ap.SndType == bp.SndType);
            default:
                return a.Equals(b);
        }
    }

    // A list or array item, or a pair's first or second value, with the type its container gives it.
    private static Constant ItemAt(Constant container, int index, out ConstantType type)
    {
        switch (container)
        {
            case ListConstant list:
                type = list.ItemType;
                return list.ElementAt(index);
            case ArrayConstant array:
                type = array.ItemType;
                return array.Values[index];
            default:
                PairConstant pair = (PairConstant)container;
                type = index == 0 ? pair.FstType : pair.SndType;
                return index == 0 ? pair.First : pair.Second;
        }
    }

    // Whether a child's own types are the very parts of the type its container gives it.
    private static bool Follows(Constant child, ConstantType given) => child switch
    {
        ListConstant list => given is ListType type && ReferenceEquals(list.ItemType, type.Element),
        ArrayConstant array => given is ArrayType type && ReferenceEquals(array.ItemType, type.Element),
        PairConstant pair => given is PairType type && ReferenceEquals(pair.FstType, type.First) && ReferenceEquals(pair.SndType, type.Second),
        _ => true
    };

    // Adds one node's kind and own content, and returns how many children follow it.
    private static int AddNode(ref HashCode hash, Constant node)
    {
        int count;
        switch (node)
        {
            case ListConstant list:
                count = list.Count;
                break;
            case ArrayConstant array:
                count = array.Values.Length;
                break;
            case PairConstant:
                count = 2;
                break;
            default:
                hash.Add(node.GetHashCode());
                return 0;
        }

        hash.Add(node.GetType());
        hash.Add(count);
        return count;
    }
}

public sealed record IntegerConstant(BigInteger Value) : Constant
{
    public override ConstantType ConstantType => ConstantType.PlutusInteger;
}

public sealed record ByteStringConstant(ReadOnlyMemory<byte> Value) : Constant
{
    public override ConstantType ConstantType => ConstantType.PlutusByteString;

    public bool Equals(ByteStringConstant? other) => other is not null && Value.Span.SequenceEqual(other.Value.Span);

    public override int GetHashCode() => BytesHash(Value.Span);
}

public sealed record StringConstant(string Value) : Constant
{
    public override ConstantType ConstantType => ConstantType.PlutusText;
}

public sealed record BoolConstant(bool Value) : Constant
{
    public static readonly BoolConstant True = new(true);
    public static readonly BoolConstant False = new(false);
    public override ConstantType ConstantType => ConstantType.PlutusBool;
}

public sealed record UnitConstant : Constant
{
    public static readonly UnitConstant Instance = new();
    public override ConstantType ConstantType => ConstantType.PlutusUnit;
}

public sealed record ListConstant(ConstantType ItemType, ImmutableArray<Constant> Values) : Constant
{
    private sealed class Cell(Constant item, Cell? next)
    {
        internal Constant Item { get; } = item;
        internal Cell? Next { get; } = next;
        internal int Count { get; } = (next?.Count ?? 0) + 1;
    }

    private readonly ImmutableArray<Constant> _items = NotDefault(Values, nameof(Values));

    // Every item in one array: default until Values is first read, and again in a copy that holds other items.
    private ImmutableArray<Constant> _values;

    // What mkCons has put before _items, newest first. A cell never changes, so lists share it: mkCons and tailList take
    // one step on a list of any length, as the node charges them.
    private Cell? Front { get; init => (field, _values) = (value, default); }
    internal int Offset { get; init => (field, _values) = (value, default); }
    public ImmutableArray<Constant> Values
    {
        get => _values is { IsDefault: false } values ? values : _values = InOneArray();
        init
        {
            _items = NotDefault(value, nameof(Values));
            Front = null;
            Offset = 0;
        }
    }
    internal int Count => (Front?.Count ?? 0) + _items.Length - Offset;
    internal bool IsListEmpty => Front is null && Offset >= _items.Length;
    internal Constant Head => Front is null ? _items[Offset] : Front.Item;
    internal Constant ElementAt(int index) => Values[index];
    public override ConstantType ConstantType => new ListType(ItemType);

    internal ListConstant Cons(Constant item) => this with { Front = new(item, Front) };

    // The list without its first count items, of which it has at least that many.
    internal ListConstant Drop(int count)
    {
        Cell? front = Front;
        for (; count > 0 && front is not null; count--)
        {
            front = front.Next;
        }

        return this with { Front = front, Offset = Offset + count };
    }

    // The items in one array, which this list does not keep.
    internal ImmutableArray<Constant> InOneArray()
    {
        if (Front is null && Offset == 0)
        {
            return _items;
        }

        ImmutableArray<Constant>.Builder all = ImmutableArray.CreateBuilder<Constant>(Count);
        for (Cell? cell = Front; cell is not null; cell = cell.Next)
        {
            all.Add(cell.Item);
        }

        all.AddRange(_items.AsSpan(Offset..));
        return all.MoveToImmutable();
    }

    public bool Equals(ListConstant? other) => ContentEquals(this, other);

    public override int GetHashCode() => ContentHash(this);
}

public sealed record PairConstant(
    ConstantType FstType,
    ConstantType SndType,
    Constant First,
    Constant Second
) : Constant
{
    public override ConstantType ConstantType => new PairType(FstType, SndType);

    public bool Equals(PairConstant? other) => ContentEquals(this, other);

    public override int GetHashCode() => ContentHash(this);
}

public sealed record DataConstant(UplcData Value) : Constant
{
    public override ConstantType ConstantType => ConstantType.PlutusData;
}

public sealed record Bls12381G1Constant(ReadOnlyMemory<byte> Value) : Constant
{
    public override ConstantType ConstantType => ConstantType.Bls12381G1Element;

    public bool Equals(Bls12381G1Constant? other) => other is not null && Value.Span.SequenceEqual(other.Value.Span);

    public override int GetHashCode() => BytesHash(Value.Span);
}

public sealed record Bls12381G2Constant(ReadOnlyMemory<byte> Value) : Constant
{
    public override ConstantType ConstantType => ConstantType.Bls12381G2Element;

    public bool Equals(Bls12381G2Constant? other) => other is not null && Value.Span.SequenceEqual(other.Value.Span);

    public override int GetHashCode() => BytesHash(Value.Span);
}

public sealed record Bls12381MlResultConstant(ReadOnlyMemory<byte> Value) : Constant
{
    public override ConstantType ConstantType => ConstantType.Bls12381MlResult;

    public bool Equals(Bls12381MlResultConstant? other) => other is not null && Value.Span.SequenceEqual(other.Value.Span);

    public override int GetHashCode() => BytesHash(Value.Span);
}

public sealed record ArrayConstant(ConstantType ItemType, ImmutableArray<Constant> Values) : Constant
{
    public ImmutableArray<Constant> Values
    {
        get;
        init => field = NotDefault(value, nameof(Values));
    } = NotDefault(Values, nameof(Values));

    public override ConstantType ConstantType => new ArrayType(ItemType);

    public bool Equals(ArrayConstant? other) => ContentEquals(this, other);

    public override int GetHashCode() => ContentHash(this);
}

public sealed record TokenEntry(ReadOnlyMemory<byte> Name, BigInteger Quantity)
{
    public bool Equals(TokenEntry? other) => other is not null && Name.Span.SequenceEqual(other.Name.Span) && Quantity == other.Quantity;

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.AddBytes(Name.Span);
        hash.Add(Quantity);
        return hash.ToHashCode();
    }
}

public sealed record CurrencyEntry(ReadOnlyMemory<byte> Currency, ImmutableArray<TokenEntry> Tokens)
{
    internal SharedItems<TokenEntry> Items { get; init; } = new(Constant.NotDefault(Tokens, nameof(Tokens)));

    public ImmutableArray<TokenEntry> Tokens
    {
        get => Items.Array;
        init => Items = new(Constant.NotDefault(value, nameof(Tokens)));
    }

    public bool Equals(CurrencyEntry? other) =>
        other is not null && Currency.Span.SequenceEqual(other.Currency.Span) && Tokens.AsSpan().SequenceEqual(other.Tokens.AsSpan());

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.AddBytes(Currency.Span);
        foreach (TokenEntry token in Tokens.AsSpan())
        {
            hash.Add(token);
        }

        return hash.ToHashCode();
    }
}

public sealed record LedgerValue(ImmutableArray<CurrencyEntry> Entries)
{
    internal SharedItems<CurrencyEntry> Items { get; init; } = new(Constant.NotDefault(Entries, nameof(Entries)));

    public ImmutableArray<CurrencyEntry> Entries
    {
        get => Items.Array;
        init => Items = new(Constant.NotDefault(value, nameof(Entries)));
    }

    internal const int MaxKeyLength = 32;
    internal static readonly BigInteger QuantityMax = (BigInteger.One << 127) - 1;
    internal static readonly BigInteger QuantityMin = -(BigInteger.One << 127);

    // The counts the cost model reads, each -1 until first read or handed on by Changed.
    private int _maxTokens = -1;
    private long _size = -1;
    private long _negatives = -1;

    // A record's copy constructor runs no field initializer, so a `with` copy sets its counts to unknown here.
    private LedgerValue(LedgerValue original)
    {
        Items = original.Items;
        _maxTokens = -1;
        _size = -1;
        _negatives = -1;
    }

    internal int MaxTokens => _maxTokens >= 0 ? _maxTokens : Measure().MaxTokens;

    internal long Size => _size >= 0 ? _size : Measure().Size;

    internal long Negatives => _negatives >= 0 ? _negatives : CountNegatives();

    internal (int MaxTokens, long Size, long Negatives) Kept => (_maxTokens, _size, _negatives);

    // The counts are not part of equality: values with the same entries are equal and hash alike.
    public bool Equals(LedgerValue? other) => other is not null && Entries.AsSpan().SequenceEqual(other.Entries.AsSpan());

    public override int GetHashCode()
    {
        HashCode hash = new();
        foreach (CurrencyEntry entry in Entries.AsSpan())
        {
            hash.Add(entry);
        }

        return hash.ToHashCode();
    }

    // The first rule this value breaks, or null: plutus buildValueWith (Value.hs:692-757), keys compared as ByteString Ord.
    internal string? Violation()
    {
        for (int i = 0; i < Entries.Length; i++)
        {
            CurrencyEntry entry = Entries[i];
            if (entry.Currency.Length > MaxKeyLength)
            {
                return $"currency symbol longer than {MaxKeyLength} bytes";
            }
            if (i > 0 && Entries[i - 1].Currency.Span.SequenceCompareTo(entry.Currency.Span) >= 0)
            {
                return "currency symbols not strictly ascending";
            }
            if (entry.Tokens.IsEmpty)
            {
                return "empty inner map";
            }
            for (int j = 0; j < entry.Tokens.Length; j++)
            {
                TokenEntry token = entry.Tokens[j];
                if (token.Name.Length > MaxKeyLength)
                {
                    return $"token name longer than {MaxKeyLength} bytes";
                }
                if (j > 0 && entry.Tokens[j - 1].Name.Span.SequenceCompareTo(token.Name.Span) >= 0)
                {
                    return "token names not strictly ascending";
                }
                if (token.Quantity.IsZero)
                {
                    return "zero quantity";
                }
                if (token.Quantity < QuantityMin || token.Quantity > QuantityMax)
                {
                    return "quantity out of 128-bit signed range";
                }
            }
        }
        return null;
    }

    // The value after one token list went from oldTokens to newTokens entries (0 for a currency added or removed), with its new negative count.
    // It reads no count, so it never walks: an unknown count stays unknown, and the largest list shrinking makes the largest unknown.
    internal LedgerValue Changed(ImmutableList<CurrencyEntry> entries, int oldTokens, int newTokens, long negatives) =>
        new([])
        {
            Items = new(entries),
            _size = _size < 0 ? -1 : _size + newTokens - oldTokens,
            _maxTokens = _maxTokens < 0 || (newTokens < oldTokens && oldTokens == _maxTokens) ? -1 : Math.Max(_maxTokens, newTokens),
            _negatives = negatives
        };

    // Both counts walk every currency. On a changed value they read InOneArray, which keeps no array: Entries would keep one that a price by depth does not pay for.
    private (int MaxTokens, long Size) Measure()
    {
        int maxTokens = 0;
        long size = 0;
        foreach (CurrencyEntry entry in Items.InOneArray)
        {
            maxTokens = Math.Max(maxTokens, entry.Items.Count);
            size += entry.Items.Count;
        }
        _maxTokens = maxTokens;
        _size = size;
        return (maxTokens, size);
    }

    private long CountNegatives()
    {
        long negatives = 0;
        foreach (CurrencyEntry entry in Items.InOneArray)
        {
            foreach (TokenEntry token in entry.Items.InOneArray)
            {
                negatives += token.Quantity.Sign < 0 ? 1 : 0;
            }
        }
        return _negatives = negatives;
    }
}

public sealed record ValueConstant(LedgerValue Value) : Constant
{
    public override ConstantType ConstantType => ConstantType.PlutusValue;
}
