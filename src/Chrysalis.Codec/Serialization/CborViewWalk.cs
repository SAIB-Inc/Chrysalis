using System.ComponentModel;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Serialization;

/// <summary>Finds one member of a case in its bytes: the walks behind the views that generated lazy unions hand out.</summary>
/// <remarks>Public for the same reason as <see cref="CborUnionWire"/>: generated code lands in the user's assembly. Every failure is a <see cref="CborDecodeException"/>.</remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class CborViewWalk
{
    /// <summary>Finds the value stored under an integer key in a map.</summary>
    /// <param name="raw">The map's exact bytes.</param>
    /// <param name="key">The key.</param>
    /// <returns>The exact bytes of the value of the first entry with that key, or an empty slice when the key is absent.</returns>
    public static ReadOnlyMemory<byte> MapValue(ReadOnlyMemory<byte> raw, int key)
    {
        try
        {
            CborReader reader = new(raw.Span);
            reader.ReadBeginMap();
            int remaining = reader.ReadSize();
            while (HasNext(reader.Buffer, remaining))
            {
                bool found = reader.ReadInt32() == key;
                int start = raw.Length - reader.Buffer.Length;
                reader.SkipDataItem();
                if (found)
                {
                    return raw[start..(raw.Length - reader.Buffer.Length)];
                }
                if (remaining > 0)
                {
                    remaining--;
                }
            }
            return default;
        }
        catch (Exception error) when (error is not CborDecodeException && CborError.IsDecodeFailure(error))
        {
            throw CborError.Wrap(error, raw, "CborViewWalk.MapValue", "map");
        }
    }

    /// <summary>Finds one item of a list, which may start with one tag as a case's own read accepts.</summary>
    /// <param name="raw">The list's exact bytes.</param>
    /// <param name="index">The zero-based position of the item.</param>
    /// <returns>The exact bytes of the item, or an empty slice when the list has no such item.</returns>
    public static ReadOnlyMemory<byte> ListItem(ReadOnlyMemory<byte> raw, int index)
    {
        CborItemCursor cursor = new(raw[TagLength(raw.Span)..], typePath: "CborViewWalk.ListItem");
        for (int position = 0; cursor.MoveNext(); position++)
        {
            if (position == index)
            {
                return cursor.Current;
            }
        }
        return default;
    }

    /// <summary>Gives the length of the header of the tag a case's bytes may start with, which the case's own read steps over.</summary>
    /// <param name="raw">The case's exact bytes.</param>
    /// <returns>1, 2, 3, 5 or 9, or zero when the bytes do not start with a whole tag and a byte after it.</returns>
    public static int TagLength(ReadOnlySpan<byte> raw) =>
        !raw.IsEmpty && (raw[0] >> 5) == 6 && (raw[0] & 0x1F) switch { < 24 => 1, 24 => 2, 25 => 3, 26 => 5, 27 => 9, _ => raw.Length } is var length && length < raw.Length ? length : 0;

    // Whether another item follows: a definite header has items left; an indefinite one has until its break, so one that runs out of bytes
    // answers yes and the read of the missing item fails.
    internal static bool HasNext(ReadOnlySpan<byte> rest, int remaining) => remaining < 0 ? rest.IsEmpty || rest[0] != 0xFF : remaining > 0;
}

/// <summary>Steps over the items of a CBOR list and gives each item's exact bytes, for this assembly's walks: <c>CborViewWalk.ListItem</c> and the enumerators of transaction bodies and inputs.</summary>
/// <remarks>The list may carry tag 258, as <c>CborList</c> accepts; any other tag, or anything that is not an array, is refused. With map items each item's keys are read as it is skipped and a repeated key from 0 to 63 is refused. Every failure is a <see cref="CborDecodeException"/>.</remarks>
internal ref struct CborItemCursor
{
    private readonly ReadOnlyMemory<byte> _list;
    private readonly string _path;
    private readonly bool _mapItems;
    private int _offset;
    private int _remaining;

    /// <summary>Starts a walk over a list.</summary>
    /// <param name="list">The list's exact bytes.</param>
    /// <param name="mapItems">Whether each item is an integer-keyed map whose keys are checked.</param>
    /// <param name="typePath">The type path an error names.</param>
    public CborItemCursor(ReadOnlyMemory<byte> list, bool mapItems = false, string typePath = "CborItemCursor")
    {
        _list = list;
        _path = typePath;
        _mapItems = mapItems;
        try
        {
            CborReader reader = new(list.Span);
            if (!list.IsEmpty && (list.Span[0] >> 5) == 6 && (!reader.TryReadSemanticTag(out ulong tag) || tag != 258))
            {
                throw CborError.Decode(list, 0, typePath, "array or set tag 258");
            }
            if (reader.Buffer.IsEmpty || (reader.Buffer[0] >> 5) != 4)
            {
                throw CborError.Decode(list, list.Length - reader.Buffer.Length, typePath, "array");
            }
            reader.ReadBeginArray();
            _remaining = reader.ReadSize();
            _offset = list.Length - reader.Buffer.Length;
        }
        catch (Exception error) when (error is not CborDecodeException && CborError.IsDecodeFailure(error))
        {
            throw CborError.Wrap(error, list, typePath, "array");
        }
    }

    /// <summary>Gets the exact bytes of the current item.</summary>
    public ReadOnlyMemory<byte> Current { get; private set; }

    /// <summary>Moves to the next item.</summary>
    /// <returns>Whether there is one.</returns>
    public bool MoveNext()
    {
        ReadOnlySpan<byte> rest = _list.Span[_offset..];
        if (_remaining < 0 && rest.IsEmpty)
        {
            throw CborError.Decode(_list, _list.Length, _path, "end of indefinite array");
        }
        if (!CborViewWalk.HasNext(rest, _remaining))
        {
            return false;
        }
        try
        {
            CborReader reader = new(rest);
            if (_mapItems)
            {
                SkipMap(ref reader, rest.Length);
            }
            else
            {
                reader.SkipDataItem();
            }
            int length = rest.Length - reader.Buffer.Length;
            Current = _list.Slice(_offset, length);
            _offset += length;
        }
        catch (Exception error) when (error is not CborDecodeException && CborError.IsDecodeFailure(error))
        {
            throw CborError.Wrap(error, _list[_offset..], _path, _mapItems ? "map" : "item", _offset);
        }
        if (_remaining > 0)
        {
            _remaining--;
        }
        return true;
    }

    // Skips one map item, reading each key and refusing a key from 0 to 63 that appears twice.
    private readonly void SkipMap(ref CborReader reader, int length)
    {
        reader.ReadBeginMap();
        int remaining = reader.ReadSize();
        ulong seen = 0;
        while (CborViewWalk.HasNext(reader.Buffer, remaining))
        {
            int keyOffset = length - reader.Buffer.Length;
            int key = reader.ReadInt32();
            if (key is >= 0 and < 64)
            {
                ulong bit = 1UL << key;
                if ((seen & bit) != 0)
                {
                    throw CborError.Decode(_list[_offset..], keyOffset, _path, "unique field key", key);
                }
                seen |= bit;
            }
            reader.SkipDataItem();
            if (remaining > 0)
            {
                remaining--;
            }
        }
        if (remaining < 0 && !reader.Buffer.IsEmpty)
        {
            _ = reader.ReadDataItem();
        }
    }
}
