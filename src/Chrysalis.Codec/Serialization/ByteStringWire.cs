using System.Buffers;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Serialization;

internal static class ByteStringWire
{
    // A tag24Path names an encoded value, whose one tag must be tag 24: another tag is refused, not skipped.
    internal static ReadOnlyMemory<byte> ReadSlice(ref CborReader reader, ReadOnlyMemory<byte> data, string? tag24Path = null)
    {
        ReadOnlySpan<byte> content = reader.Buffer;
        if (!content.IsEmpty && (content[0] >> 5) == 6)
        {
            CborReader probe = reader;
            try
            {
                _ = probe.TryReadSemanticTag(out ulong tag);
                if (tag24Path is not null && tag != 24)
                {
                    throw CborError.Decode(data, data.Length - reader.Buffer.Length, tag24Path, "tag 24", tag);
                }

                content = probe.Buffer;
            }
            catch (SAIB.Cbor.CborException)
            {
                // Let the real reader report a malformed tag at its original offset.
            }
        }

        if (!content.IsEmpty && content[0] == 0x5F)
        {
            return reader.ReadByteStringToArray();
        }

        ReadOnlySpan<byte> bytes = reader.ReadByteString();
        int after = data.Length - reader.Buffer.Length;
        return data.Slice(after - bytes.Length, bytes.Length);
    }

    internal static void Read(ReadOnlyMemory<byte> data, string fieldPath, out ReadOnlyMemory<byte> value, out int bytesConsumed, bool tag24 = false)
    {
        CborReader reader = new(data.Span);
        try
        {
            value = ReadSlice(ref reader, data, tag24 ? fieldPath : null);
        }
        catch (Exception error) when (CborError.ShouldWrapReader(error, 0, fieldPath))
        {
            throw CborError.Reader(error, data, reader.Buffer.Length, 0, false, fieldPath, CborError.Expected(typeof(ReadOnlyMemory<byte>)));
        }

        bytesConsumed = data.Length - reader.Buffer.Length;
    }

    internal static void Write(IBufferWriter<byte> output, ReadOnlyMemory<byte> raw, ReadOnlyMemory<byte> value, bool tag24)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!raw.IsEmpty)
        {
            output.Write(raw.Span);
            return;
        }

        WriteFresh(output, value, tag24);
    }

    internal static ReadOnlyMemory<byte> Encode(ReadOnlyMemory<byte> value, bool tag24)
    {
        ArrayBufferWriter<byte> buffer = new(value.Length + 11);
        WriteFresh(buffer, value, tag24);
        return buffer.WrittenMemory;
    }

    private static void WriteFresh(IBufferWriter<byte> output, ReadOnlyMemory<byte> value, bool tag24)
    {
        CborWriter writer = new(output);
        if (tag24)
        {
            writer.WriteSemanticTag(24);
        }
        writer.WriteByteString(value.Span);
    }
}
