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
    public partial long Value { get; }
}

[CborSerializable]
public readonly partial record struct MetadatumIntUlong : ICborType
{
    public partial ulong Value { get; }
}
