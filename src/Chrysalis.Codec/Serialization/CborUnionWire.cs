using System.ComponentModel;
using System.Runtime.CompilerServices;
using SAIB.Cbor;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Serialization;

/// <summary>Dispatch lookahead and write-time checks invoked by generated codecs.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class CborUnionWire
{
    /// <summary>Converts a compact constructor tag to its alternative, or returns -1.</summary>
    public static int CompactAlternative(ulong tag) => tag switch
    {
        >= 121 and <= 127 => (int)tag - 121,
        >= 1280 and <= 1400 => (int)tag - 1273,
        _ => -1
    };

    /// <summary>Recognizes both forms of constructor tag.</summary>
    public static bool IsConstrTag(ulong tag) => tag == 102 || CompactAlternative(tag) >= 0;

    /// <summary>Writes a constructor tag and, for tag 102, its envelope header and alternative.</summary>
    public static void WriteTag(ref CborWriter writer, int alternative)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(alternative);
        if (alternative <= 127)
        {
            writer.WriteSemanticTag((ulong)(alternative + (alternative < 7 ? 121 : 1273)));
            return;
        }
        writer.WriteSemanticTag(102);
        writer.WriteBeginArray(2);
        writer.WriteUInt64((ulong)alternative);
    }

    /// <summary>Reads the header and alternative immediately after tag 102.</summary>
    public static int ReadAlternative(ref CborReader reader, ReadOnlyMemory<byte> data, string typePath, out bool indefiniteEnvelope)
    {
        int arrayStart = data.Length - reader.Buffer.Length;
        reader.ReadBeginArray();
        int size = reader.ReadSize();
        if (size is not (2 or -1))
        {
            throw CborError.Decode(data, arrayStart, typePath, "two-item constructor envelope", size);
        }
        indefiniteEnvelope = size == -1;
        int offset = data.Length - reader.Buffer.Length;
        ulong alternative = reader.ReadUInt64();
        if (alternative > int.MaxValue)
        {
            throw CborError.Decode(data, offset, typePath, "constructor index out of range for Int32", alternative);
        }
        return (int)alternative;
    }

    /// <summary>Consumes the required break of an indefinite tag 102 envelope.</summary>
    public static void ReadEnvelopeEnd(ref CborReader reader, ReadOnlyMemory<byte> data, string typePath)
    {
        if (reader.Buffer.IsEmpty || reader.Buffer[0] != 0xFF)
        {
            throw CborError.Decode(data, data.Length - reader.Buffer.Length, typePath, "end of constructor envelope");
        }
        reader.SkipDataItem();
    }

    /// <summary>Reads only the constructor alternative, for dispatch without decoding the fields.</summary>
    public static int PeekAlternative(ReadOnlyMemory<byte> data, string typePath)
    {
        CborReader reader = new(data.Span);
        if (!data.IsEmpty && reader.TryReadSemanticTag(out ulong tag))
        {
            if (tag == 102) { return ReadAlternative(ref reader, data, typePath, out _); }
            int alternative = CompactAlternative(tag);
            if (alternative >= 0) { return alternative; }
        }
        throw CborError.Decode(data, 0, typePath, "Plutus constructor tag");
    }

    /// <summary>Bounded dispatch lookahead: returns the exact item count up to the cap (<paramref name="maxNeeded"/>, or zero if negative), cap plus one as soon as the count exceeds it (without scanning further indefinite items), or <c>-1</c> if an indefinite array at or below the cap is unterminated.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ReadArrayLength(ReadOnlySpan<byte> data, int maxNeeded)
    {
        int cap = maxNeeded < 0 ? 0 : maxNeeded;
        CborReader reader = new(data);
        reader.ReadBeginArray();
        int size = reader.ReadSize();
        if (size >= 0) { return size > cap ? cap + 1 : size; }
        int count = 0;
        while (!reader.Buffer.IsEmpty && reader.Buffer[0] != 0xFF)
        {
            reader.SkipDataItem();
            if (++count > cap) { return count; }
        }
        return !reader.Buffer.IsEmpty && reader.Buffer[0] == 0xFF ? count : -1;
    }

    /// <summary>The error for writing a union that holds no case.</summary>
    public static Exception Uninitialized(string unionPath) => CborError.Validation(-1, unionPath, "initialized union value", "default value");

    /// <summary>Refuses a union case that cannot be written: one with no bytes, or, with an <paramref name="index"/>, one whose first bytes are not the declared tag, list header and index.</summary>
    /// <remarks>It reads only the header; a definite item count outside <paramref name="minItems"/> to <paramref name="maxItems"/> is refused. A reader error becomes a <see cref="CborValidationException"/>.</remarks>
    public static void CheckCase(ReadOnlyMemory<byte> raw, string unionPath, int index = -1, int minItems = 0, int maxItems = int.MaxValue, int? tag = null)
    {
        if (raw.IsEmpty) { throw Uninitialized(unionPath); }
        if (index < 0) { return; }
        try
        {
            CborReader reader = new(raw.Span);
            if (tag is int expectedTag && (!reader.TryReadSemanticTag(out ulong actualTag) || actualTag != (ulong)expectedTag))
            {
                throw CborError.Validation(0, unionPath, $"tag {expectedTag}", CborError.Actual(raw, 0));
            }
            int arrayStart = raw.Length - reader.Buffer.Length;
            if (reader.Buffer.IsEmpty || (reader.Buffer[0] >> 5) != 4) { throw CborError.Validation(arrayStart, unionPath, "array", CborError.Actual(raw, arrayStart)); }
            reader.ReadBeginArray();
            int count = reader.ReadSize();
            if (count == 0 || (count > 0 && (count < minItems || count > maxItems)))
            {
                throw CborError.Validation(arrayStart, unionPath, $"array length {minItems}..{maxItems}", $"array length {count}");
            }
            int offset = raw.Length - reader.Buffer.Length;
            if (reader.Buffer.IsEmpty || (reader.Buffer[0] >> 5) is not (0 or 1)) { throw CborError.Validation(offset, unionPath, $"index {index}", CborError.Actual(raw, offset)); }
            int actualIndex = reader.ReadInt32();
            if (actualIndex != index) { throw CborError.Validation(offset, unionPath, $"index {index}", $"index {actualIndex}"); }
        }
        catch (CborException error) { throw CborError.Validation(Math.Max(0, error.Offset), unionPath, "valid CBOR union item", error.Message, error); }
    }

    /// <summary>Refuses a list whose definite item count lies outside <paramref name="minItems"/> to <paramref name="maxItems"/>, as the dispatch of a union does before it reads a case; an indefinite header passes.</summary>
    /// <remarks>It reads only the header.</remarks>
    public static void CheckItemCount(ReadOnlyMemory<byte> raw, string unionPath, int minItems, int maxItems)
    {
        int count;
        try
        {
            CborReader reader = new(raw.Span);
            reader.ReadBeginArray();
            count = reader.ReadSize();
        }
        catch (CborException error)
        {
            throw CborError.Wrap(error, raw, unionPath, "array");
        }
        if (count >= 0 && (count < minItems || count > maxItems))
        {
            throw CborError.Decode(raw, 0, unionPath, $"{minItems} to {maxItems} items", count);
        }
    }

    /// <summary>Reads <see cref="ICborType.Raw"/> in place from a boxed case of type <typeparamref name="T"/> that declares the getter itself, without copying or boxing the case again.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlyMemory<byte> CaseRaw<T>(object value) where T : struct, ICborType => Unsafe.Unbox<T>(value).Raw;
}
