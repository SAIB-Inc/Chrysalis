using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for <see cref="DatumOption"/> to access option tag and data.
/// </summary>
public static class DatumOptionExtensions
{
    /// <summary>
    /// Datum option accessors across kinds.
    /// </summary>
    /// <param name="self">The datum option instance.</param>
    extension(DatumOption self)
    {
        /// <summary>
        /// Gets the option tag indicating the datum type (hash or inline).
        /// </summary>
        /// <value>The option tag value.</value>
        public int Option => self switch
        {
            DatumHashOption datumHashOption => datumHashOption.Tag,
            InlineDatumOption inlineDatumOption => inlineDatumOption.Tag,
            null => UnionRefusal.Default<int>(nameof(DatumOption))
        };

        /// <summary>
        /// Gets the inline datum data bytes, or empty if the datum is a hash reference.
        /// </summary>
        /// <value>The datum data bytes.</value>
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
        /// Handles the serialize → PlutusData roundtrip → tag-24 wrapping automatically.
        /// </summary>
        public static InlineDatumOption From<T>(T value) where T : ICborType
        {
            ArgumentNullException.ThrowIfNull(value);
            byte[] plutusBytes = CborSerializer.Serialize(
                CborSerializer.Deserialize<PlutusData>(CborSerializer.Serialize(value)));
            return InlineDatumOption.Create(new CborEncodedValue(plutusBytes));
        }
    }
}
