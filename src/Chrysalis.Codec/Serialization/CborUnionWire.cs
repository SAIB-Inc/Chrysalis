using System.ComponentModel;
using System.Runtime.CompilerServices;
using SAIB.Cbor;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Serialization;

/// <summary>Dispatch lookahead and write-time checks invoked by generated <c>union</c> codecs.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class CborUnionWire
{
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
