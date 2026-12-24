using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for <see cref="DatumOption"/> to access option tag and data.
/// </summary>
public static class DatumOptionExtensions
{
    extension(DatumOption self)
    {
        /// <summary>
        /// Gets the option tag indicating the datum type (hash or inline).
        /// </summary>
        public int Option => self switch
        {
            DatumHashOption datumHashOption => datumHashOption.Tag,
            InlineDatumOption inlineDatumOption => inlineDatumOption.Tag,
            null => UnionRefusal.Default<int>(nameof(DatumOption))
        };

        /// <summary>
        /// Gets the inline datum data bytes, or empty if the datum is a hash reference.
        /// </summary>
        public ReadOnlyMemory<byte> Data => self switch
        {
            InlineDatumOption inlineDatumOption => inlineDatumOption.Data.Value,
            _ => ReadOnlyMemory<byte>.Empty
        };
    }

    /// <summary>Inline datum option factories.</summary>
    extension(InlineDatumOption)
    {
        /// <summary>
        /// Creates an <see cref="InlineDatumOption"/> from a typed CBOR value.
        /// Serializes the value once, checks that those bytes are one item that reads as PlutusData down to every leaf, and wraps the same bytes in tag 24.
        /// </summary>
        /// <exception cref="CborDecodeException">The value's encoding is not PlutusData, at the top or anywhere inside, such as a bool, text, a float or null in a field, a byte string or chunk over 64 bytes, or bytes after the item.</exception>
        public static InlineDatumOption From<T>(T value) where T : ICborType
        {
            ArgumentNullException.ThrowIfNull(value);
            byte[] plutusBytes = CborSerializer.Serialize(value);
            ReadToLeaves(CborSerializer.Deserialize<PlutusData>(plutusBytes, out int consumed));
            if (consumed != plutusBytes.Length) { throw CborError.Decode(plutusBytes, consumed, nameof(PlutusData), "single CBOR data item", "trailing bytes"); }
            return InlineDatumOption.Create(new CborEncodedValue(plutusBytes));
        }
    }

    // A constructor's fields, a list's items and a map's keys and values are read only when reached, so each is read here:
    // an item that is not Plutus data throws CborDecodeException. A loop, not recursion, so deep data needs no deep stack.
    private static void ReadToLeaves(PlutusData data)
    {
        Stack<PlutusData> pending = new();
        pending.Push(data);
        while (pending.TryPop(out PlutusData item))
        {
            if (item is PlutusConstr constr)
            {
                foreach (PlutusData field in constr.Fields)
                {
                    pending.Push(field);
                }
            }
            else if (item is PlutusList list)
            {
                foreach (PlutusData element in list.Value)
                {
                    pending.Push(element);
                }
            }
            else if (item is PlutusMap map)
            {
                foreach (KeyValuePair<PlutusData, PlutusData> pair in map.Value)
                {
                    pending.Push(pair.Key);
                    pending.Push(pair.Value);
                }
            }
            else if (item is PlutusBoundedBytes or PlutusBigUint or PlutusBigNint)
            {
                CheckBoundedBytes(item.Raw);
            }
        }
    }

    // The node's bounded bytes (PlutusCore/Data.hs decodeBoundedBytes): no definite byte string over 64 bytes, nor any chunk of an
    // indefinite one, in a bignum too. A negative integer that fills 64 bits is read as a bignum but holds no byte string.
    private static void CheckBoundedBytes(ReadOnlyMemory<byte> raw)
    {
        CborReader reader = new(raw.Span);
        if ((raw.Span[0] >> 5) == 6) { _ = reader.TryReadSemanticTag(out _); }
        if (reader.Buffer[0] == 0x5F) { reader = new(reader.Buffer[1..]); }
        while (!reader.Buffer.IsEmpty && (reader.Buffer[0] >> 5) == 2)
        {
            int start = raw.Length - reader.Buffer.Length;
            int length = reader.ReadByteString().Length;
            if (length > PlutusWire.BoundedBytesSize)
            {
                throw CborError.Decode(raw, start, nameof(PlutusData), "byte string of at most 64 bytes", $"{length} bytes");
            }
        }
    }
}
