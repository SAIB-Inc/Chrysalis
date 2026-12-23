using System.Text;

namespace Chrysalis.Codec.CodeGen;

public sealed partial class CborSerializerCodeGen
{
    // A declared hash or id type: [CborHash(n)] on a public top-level readonly partial struct.
    internal readonly record struct HashModel(string? Namespace, string Name, int Size)
    {
        internal string FullName => Namespace is null ? Name : $"{Namespace}.{Name}";
        internal string GlobalName => $"global::{FullName}";
    }

    private static class HashEmitter
    {
        // The whole template for one type. The wire reading and writing live in HashWire (public, hidden), so the template stays text.
        internal static string Emit(HashModel model)
        {
            string n = model.Name;
            string full = model.FullName;
            int size = model.Size;
            string declaration = $$"""
                /// <summary>A {{size}}-byte value that owns its bytes: equal by content, ordered bytewise, usable as a dictionary key.</summary>
                public readonly partial struct {{n}} : global::System.IEquatable<{{n}}>, global::System.IComparable<{{n}}>
                {
                    [global::System.Runtime.CompilerServices.InlineArray({{size}})]
                    private struct IdBuffer
                    {
                        private byte _element0;
                    }

                    private readonly IdBuffer _bytes;

                    /// <summary>The number of bytes in the value.</summary>
                    public const int Size = {{size}};

                    /// <summary>Creates a value from exactly <see cref="Size"/> bytes, which it copies.</summary>
                    /// <param name="bytes">The bytes.</param>
                    /// <exception cref="global::System.ArgumentException">The length is not <see cref="Size"/>.</exception>
                    public {{n}}(global::System.ReadOnlySpan<byte> bytes)
                    {
                        if (bytes.Length != Size)
                        {
                            throw new global::System.ArgumentException("A {{n}} is {{size}} bytes, not " + bytes.Length.ToString(global::System.Globalization.CultureInfo.InvariantCulture) + ".", nameof(bytes));
                        }

                        bytes.CopyTo(_bytes);
                    }

                    /// <summary>The value's own bytes, with no copy.</summary>
                    /// <returns>A span over the value.</returns>
                    [global::System.Diagnostics.CodeAnalysis.UnscopedRef]
                    public global::System.ReadOnlySpan<byte> AsSpan() => _bytes;

                    /// <summary>Copies the bytes to a new array.</summary>
                    /// <returns>A new array of <see cref="Size"/> bytes.</returns>
                    public byte[] ToArray() => AsSpan().ToArray();

                    /// <inheritdoc/>
                    public bool Equals({{n}} other) => global::System.MemoryExtensions.SequenceEqual(AsSpan(), other.AsSpan());

                    /// <inheritdoc/>
                    public override bool Equals([global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] object? obj) => obj is {{n}} other && Equals(other);

                    /// <inheritdoc/>
                    public override int GetHashCode()
                    {
                        global::System.HashCode hash = default;
                        hash.AddBytes(AsSpan());
                        return hash.ToHashCode();
                    }

                    /// <inheritdoc/>
                    public int CompareTo({{n}} other) => global::System.MemoryExtensions.SequenceCompareTo(AsSpan(), other.AsSpan());

                    /// <summary>Whether the two values hold the same bytes.</summary>
                    public static bool operator ==({{n}} left, {{n}} right) => left.Equals(right);

                    /// <summary>Whether the two values differ.</summary>
                    public static bool operator !=({{n}} left, {{n}} right) => !left.Equals(right);

                    /// <summary>Whether <paramref name="left"/> sorts before <paramref name="right"/> bytewise.</summary>
                    public static bool operator <({{n}} left, {{n}} right) => left.CompareTo(right) < 0;

                    /// <summary>Whether <paramref name="left"/> sorts before or equal to <paramref name="right"/> bytewise.</summary>
                    public static bool operator <=({{n}} left, {{n}} right) => left.CompareTo(right) <= 0;

                    /// <summary>Whether <paramref name="left"/> sorts after <paramref name="right"/> bytewise.</summary>
                    public static bool operator >({{n}} left, {{n}} right) => left.CompareTo(right) > 0;

                    /// <summary>Whether <paramref name="left"/> sorts after or equal to <paramref name="right"/> bytewise.</summary>
                    public static bool operator >=({{n}} left, {{n}} right) => left.CompareTo(right) >= 0;

                    /// <summary>The {{size * 2}} lower-case hexadecimal digits of the value.</summary>
                    /// <returns>The hex text.</returns>
                    public override string ToString() => global::System.Convert.ToHexStringLower(AsSpan());

                    /// <summary>Parses {{size * 2}} hexadecimal digits, in either case.</summary>
                    /// <param name="text">The hex text.</param>
                    /// <returns>The value.</returns>
                    /// <exception cref="global::System.FormatException">The text is not {{size * 2}} hexadecimal digits.</exception>
                    public static {{n}} Parse(string text)
                    {
                        global::System.ArgumentNullException.ThrowIfNull(text);
                        return Parse(global::System.MemoryExtensions.AsSpan(text));
                    }

                    /// <summary>Parses {{size * 2}} hexadecimal digits, in either case.</summary>
                    /// <param name="text">The hex text.</param>
                    /// <returns>The value.</returns>
                    /// <exception cref="global::System.FormatException">The text is not {{size * 2}} hexadecimal digits.</exception>
                    public static {{n}} Parse(global::System.ReadOnlySpan<char> text) =>
                        TryParse(text, out {{n}} result) ? result : throw new global::System.FormatException("A {{n}} is {{size * 2}} hexadecimal digits.");

                    /// <summary>Tries to parse {{size * 2}} hexadecimal digits, in either case.</summary>
                    /// <param name="text">The hex text.</param>
                    /// <param name="result">The value, or the zero value when the text is not valid.</param>
                    /// <returns>Whether the text was valid.</returns>
                    public static bool TryParse(global::System.ReadOnlySpan<char> text, out {{n}} result)
                    {
                        global::System.Span<byte> buffer = stackalloc byte[Size];
                        if (text.Length == Size * 2
                            && global::System.Convert.FromHexString(text, buffer, out _, out int written) == global::System.Buffers.OperationStatus.Done
                            && written == Size)
                        {
                            result = new {{n}}(buffer);
                            return true;
                        }

                        result = default;
                        return false;
                    }

                    /// <summary>Reads a byte string of exactly <see cref="Size"/> bytes.</summary>
                    /// <param name="data">The CBOR item.</param>
                    /// <returns>The value.</returns>
                    public static {{n}} Read(global::System.ReadOnlyMemory<byte> data) =>
                        new(global::Chrysalis.Codec.Serialization.HashWire.Read(data, "{{full}}", Size, out _).Span);

                    /// <summary>Reads a byte string of exactly <see cref="Size"/> bytes.</summary>
                    /// <param name="data">The CBOR item.</param>
                    /// <param name="bytesConsumed">The number of bytes of <paramref name="data"/> read.</param>
                    /// <returns>The value.</returns>
                    public static {{n}} Read(global::System.ReadOnlyMemory<byte> data, out int bytesConsumed) =>
                        new(global::Chrysalis.Codec.Serialization.HashWire.Read(data, "{{full}}", Size, out bytesConsumed).Span);

                    /// <summary>Writes the value as one definite byte string.</summary>
                    /// <param name="output">The destination.</param>
                    /// <param name="value">The value.</param>
                    public static void Write(global::System.Buffers.IBufferWriter<byte> output, {{n}} value) =>
                        global::Chrysalis.Codec.Serialization.HashWire.Write(output, value.AsSpan());
                }
                """;
            StringBuilder sb = new StringBuilder().AppendLine("// <auto-generated/>").AppendLine("#nullable enable").AppendLine();
            if (model.Namespace is not null)
            {
                _ = sb.Append("namespace ").Append(model.Namespace).AppendLine(";").AppendLine();
            }

            return sb.AppendLine(declaration).ToString();
        }
    }
}
