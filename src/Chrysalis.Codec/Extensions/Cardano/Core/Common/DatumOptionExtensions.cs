using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;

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
        /// Serializes the value once, checks that those bytes read as PlutusData down to every leaf, and wraps the same bytes in tag 24.
        /// </summary>
        /// <exception cref="CborDecodeException">The value's encoding is not PlutusData, at the top or anywhere inside, such as a bool, text, a float or null in a field.</exception>
        public static InlineDatumOption From<T>(T value) where T : ICborType
        {
            ArgumentNullException.ThrowIfNull(value);
            byte[] plutusBytes = CborSerializer.Serialize(value);
            ReadToLeaves(CborSerializer.Deserialize<PlutusData>(plutusBytes));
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
        }
    }
}
