using System.Buffers;
using System.ComponentModel;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Serialization;

/// <summary>Keeps the pairs a map record has no field for when one of its fields is assigned.</summary>
/// <remarks>Public for the same reason as <see cref="CborUnionWire"/>: generated code lands in the user's assembly. Every key is read as the record's own reader reads it.</remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class CborUnknownPairs
{
    /// <summary>Rewrites an edited map record over the bytes it was read from, when those bytes hold a pair outside its fields.</summary>
    /// <param name="previous">The record's bytes before the assignment.</param>
    /// <param name="fields">The record's field keys.</param>
    /// <param name="value">The record after the assignment, holding no bytes.</param>
    /// <param name="write">The record's writer.</param>
    /// <returns>The map with each old pair in its place: an unknown pair as it was, a field as the writer writes it now, a field that is now absent left out, and a field that is new at the end. An empty slice when every old key is a field.</returns>
    public static ReadOnlyMemory<byte> Keep<TKey, T>(ReadOnlyMemory<byte> previous, Dictionary<TKey, Type> fields, T value, Action<IBufferWriter<byte>, T> write)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(write);
        if (previous.IsEmpty)
        {
            return default;
        }

        List<(TKey Key, Range Pair)> old = Pairs<TKey>(previous.Span, out _);
        int unknown = old.Count(pair => !fields.ContainsKey(pair.Key));
        if (unknown == 0)
        {
            return default;
        }

        ArrayBufferWriter<byte> scratch = new();
        write(scratch, value);
        ReadOnlySpan<byte> fresh = scratch.WrittenSpan;
        List<(TKey Key, Range Pair)> current = Pairs<TKey>(fresh, out int size);
        if (size >= 0)
        {
            size += unknown;
        }

        ArrayBufferWriter<byte> output = new();
        output.Write(fresh[..CborViewWalk.TagLength(fresh)]);
        CborWriter writer = new(output);
        writer.WriteBeginMap(size);
        foreach ((TKey key, Range pair) in old)
        {
            int field = current.FindIndex(item => EqualityComparer<TKey>.Default.Equals(item.Key, key));
            if (field >= 0)
            {
                output.Write(fresh[current[field].Pair]);
                current.RemoveAt(field);
            }
            else if (!fields.ContainsKey(key))
            {
                output.Write(previous.Span[pair]);
            }
        }

        foreach ((_, Range pair) in current)
        {
            output.Write(fresh[pair]);
        }

        writer.WriteEndMap(size);
        return output.WrittenMemory;
    }

    // The pairs of a map that may start with one tag: each key and the exact bytes of its pair. The size is -1 for an indefinite map.
    private static List<(TKey Key, Range Pair)> Pairs<TKey>(ReadOnlySpan<byte> map, out int size)
    {
        CborReader reader = new(map[CborViewWalk.TagLength(map)..]);
        reader.ReadBeginMap();
        size = reader.ReadSize();
        List<(TKey Key, Range Pair)> pairs = [];
        int remaining = size;
        while (CborViewWalk.HasNext(reader.Buffer, remaining))
        {
            int start = map.Length - reader.Buffer.Length;
            TKey key = typeof(TKey) == typeof(string) ? (TKey)(object)reader.ReadString()! : (TKey)(object)reader.ReadInt32();
            reader.SkipDataItem();
            pairs.Add((key, start..(map.Length - reader.Buffer.Length)));
            if (remaining > 0)
            {
                remaining--;
            }
        }

        return pairs;
    }
}
