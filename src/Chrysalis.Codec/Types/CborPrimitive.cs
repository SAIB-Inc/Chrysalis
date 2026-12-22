using System.Buffers;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types;

[CborSerializable]
[CborUnion]
public readonly partial union CborPrimitive(CborInt, CborLong, CborUInt, CborULong, CborString, CborBool, CborBytes, CborFloat, CborDouble, CborNull, CborArray, CborMap) : ICborType;

[CborSerializable]
public readonly partial record struct CborInt : ICborType
{
    public partial int Value { get; }
}

[CborSerializable]
public readonly partial record struct CborLong : ICborType
{
    public partial long Value { get; }
}

[CborSerializable]
public readonly partial record struct CborUInt : ICborType
{
    public partial uint Value { get; }
}

[CborSerializable]
public readonly partial record struct CborULong : ICborType
{
    public partial ulong Value { get; }
}

[CborSerializable]
public readonly partial record struct CborString : ICborType
{
    public partial string Value { get; }
}

[CborSerializable]
public readonly partial record struct CborBool : ICborType
{
    public partial bool Value { get; }
}

[CborSerializable]
public readonly partial record struct CborBytes : ICborType
{
    public partial byte[] Value { get; }
}

[CborSerializable]
public readonly partial record struct CborFloat : ICborType
{
    public partial float Value { get; }
}

[CborSerializable]
public readonly partial record struct CborDouble : ICborType
{
    public partial double Value { get; }
}

public readonly record struct CborNull : ICborType
{
    private static readonly byte[] NullByte = [0xF6];

    public ReadOnlyMemory<byte> Raw => NullByte;
    public ulong ConstrIndex => 0;
    public bool IsIndefinite => false;

    public static CborNull Read(ReadOnlyMemory<byte> data, out int bytesConsumed)
    {
        if (data.Span is not [0xF6, ..])
        {
            throw CborError.Decode(data, 0, nameof(CborNull), "null (F6)", CborError.Actual(data, 0));
        }
        bytesConsumed = 1;
        return default;
    }

    public static void Write(IBufferWriter<byte> output, CborNull value)
    {
        ArgumentNullException.ThrowIfNull(output);
        output.Write(value.Raw.Span);
    }
}

[CborSerializable]
public readonly partial record struct CborArray : ICborType
{
    public partial List<CborPrimitive> Value { get; }
}

[CborSerializable]
public readonly partial record struct CborMap : ICborType
{
    public partial List<KeyValuePair<CborPrimitive, CborPrimitive>> Value { get; }
}
