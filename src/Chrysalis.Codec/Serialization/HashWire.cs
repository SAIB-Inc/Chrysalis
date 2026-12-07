using System.Buffers;
using System.ComponentModel;
using System.Globalization;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Serialization;

/// <summary>Wire reading and writing for the generated code of <see cref="Attributes.CborHashAttribute"/> types.</summary>
/// <remarks>Public because the attribute is public and its generator runs in a consumer's compilation; not for direct use.</remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class HashWire
{
    /// <summary>Reads one byte string and checks its logical length.</summary>
    /// <param name="data">The CBOR item.</param>
    /// <param name="typePath">The full name of the type being read.</param>
    /// <param name="size">The exact length the type holds.</param>
    /// <param name="bytesConsumed">The number of bytes of <paramref name="data"/> read.</param>
    /// <returns>The validated bytes (a slice of <paramref name="data"/>, or a new array for a chunked string).</returns>
    /// <exception cref="CborValidationException">The byte string is not <paramref name="size"/> bytes long.</exception>
    public static ReadOnlyMemory<byte> Read(ReadOnlyMemory<byte> data, string typePath, int size, out int bytesConsumed)
    {
        ArgumentNullException.ThrowIfNull(typePath);
        ByteStringWire.Read(data, typePath, out ReadOnlyMemory<byte> value, out bytesConsumed);
        if (value.Length != size)
        {
            throw CborError.Validation(0, typePath, $"{size.ToString(CultureInfo.InvariantCulture)}-byte {typePath.AsSpan(typePath.AsSpan().LastIndexOf('.') + 1)}",
                value.Length.ToString(CultureInfo.InvariantCulture));
        }

        return value;
    }

    /// <summary>Writes the bytes as one definite byte string.</summary>
    /// <param name="output">The destination.</param>
    /// <param name="value">The bytes.</param>
    public static void Write(IBufferWriter<byte> output, ReadOnlySpan<byte> value)
    {
        ArgumentNullException.ThrowIfNull(output);
        CborWriter writer = new(output);
        writer.WriteByteString(value);
    }
}
