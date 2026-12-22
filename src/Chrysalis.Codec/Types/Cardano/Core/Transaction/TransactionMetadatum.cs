using System.Buffers.Binary;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Transaction;

[CborSerializable]
[CborUnion]
public readonly partial union TransactionMetadatum(MetadatumMap, MetadatumList, MetadatumBytes, MetadatumText, MetadatumIntLong, MetadatumIntUlong) : ICborType;

[CborSerializable]
public readonly partial record struct MetadatumMap : ICborType
{
    public partial List<KeyValuePair<TransactionMetadatum, TransactionMetadatum>> Value { get; }
}

[CborSerializable]
public readonly partial record struct MetadatumList : ICborType
{
    public partial List<TransactionMetadatum> Value { get; }
}

[CborSerializable]
public readonly partial record struct MetadatumBytes : ICborType
{
    public partial byte[] Value { get; }
}

[CborSerializable]
public readonly partial record struct MetadatumText : ICborType
{
    public partial string Value { get; }
}

[CborSerializable]
[CborUnion]
public readonly partial union MetadatumInt(MetadatumIntLong, MetadatumIntUlong) : ICborType;

[CborSerializable]
public readonly partial record struct MetadatumIntLong : ICborType
{
    /// <summary>The value as a <see cref="long"/>; it throws below long.MinValue: use <see cref="WideValue"/>.</summary>
    public partial long Value { get; }

    /// <summary>The value as an <see cref="Int128"/>, down to -2^64; it does not throw below long.MinValue.</summary>
    public Int128 WideValue => Raw.Span is [0x3B, ..] ? -1 - (Int128)BinaryPrimitives.ReadUInt64BigEndian(Raw.Span[1..]) : Value;
}

[CborSerializable]
public readonly partial record struct MetadatumIntUlong : ICborType
{
    public partial ulong Value { get; }
}
