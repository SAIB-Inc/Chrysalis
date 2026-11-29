using System.Globalization;
using Chrysalis.Codec.Serialization;
using SAIB.Cbor;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Types.Cardano.Core.Protocol;

internal static class ProtocolUpdateWire
{
    internal static ProtocolParamUpdate Read(ReadOnlyMemory<byte> data, out int consumed)
    {
        (bool babbage, int expectedConsumed) = ScanMap(data);
        ProtocolParamUpdate update = babbage
            ? new ProtocolParamUpdate(BabbageProtocolParamUpdate.Read(data, out consumed))
            : new ProtocolParamUpdate(ConwayProtocolParamUpdate.Read(data, out consumed));
        if (consumed != expectedConsumed || consumed <= 0)
        {
            throw CborError.Decode(data, 0, nameof(ProtocolParamUpdate), "complete protocol parameter update map");
        }
        return update;
    }

    private static (bool Babbage, int ItemLength) ScanMap(ReadOnlyMemory<byte> data)
    {
        if (data.IsEmpty || (data.Span[0] >> 5) != 5) { throw CborError.Decode(data, 0, nameof(ProtocolParamUpdate), "map", CborError.Actual(data, 0)); }
        try
        {
            // Common keys have an identical representation. Babbage-only and Conway-only
            // fields select their schema; a mixture is not a known update in either era.
            CborReader reader = new(data.Span);
            reader.ReadBeginMap();
            int remaining = reader.ReadSize();
            bool isIndefinite = remaining < 0;
            bool babbage = false;
            bool conway = false;
            while (remaining > 0 || (isIndefinite && !reader.Buffer.IsEmpty && reader.Buffer[0] != 0xFF))
            {
                int offset = data.Length - reader.Buffer.Length;
                if (reader.Buffer.IsEmpty || (reader.Buffer[0] >> 5) is not (0 or 1)) { throw CborError.Decode(data, offset, nameof(ProtocolParamUpdate), "integer", CborError.Actual(data, offset)); }
                int key = reader.ReadInt32();
                babbage |= key is 12 or 13 or 14 or 15;
                conway |= key is >= 25 and <= 33;
                if (babbage && conway) { throw CborError.Decode(data, offset, nameof(ProtocolParamUpdate), "one era's update fields", key.ToString(CultureInfo.InvariantCulture)); }

                int valOffset = data.Length - reader.Buffer.Length;
                if (reader.Buffer.IsEmpty || reader.Buffer[0] == 0xFF) { throw CborError.Decode(data, valOffset, nameof(ProtocolParamUpdate), "map value", CborError.Actual(data, valOffset)); }
                reader.SkipDataItem();
                remaining -= remaining > 0 ? 1 : 0;
            }
            if (isIndefinite)
            {
                int breakOffset = data.Length - reader.Buffer.Length;
                if (reader.Buffer.IsEmpty || reader.Buffer[0] != 0xFF) { throw CborError.Decode(data, breakOffset, nameof(ProtocolParamUpdate), "end of indefinite map", "end of input"); }
                _ = reader.ReadDataItem();
            }
            return (babbage, data.Length - reader.Buffer.Length);
        }
        catch (CborException error)
        {
            throw CborError.Wrap(error, data, nameof(ProtocolParamUpdate), "registered union shape");
        }
    }
}
