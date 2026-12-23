using System.Globalization;
using Chrysalis.Codec.Serialization;
using SAIB.Cbor;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Types.Cardano.Core.Protocol;

internal static class ProtocolUpdateWire
{
    internal static ProtocolParamUpdate Read(ReadOnlyMemory<byte> data, out int consumed)
    {
        (bool babbage, bool dijkstra, int expectedConsumed) = ScanMap(data);
        ProtocolParamUpdate update = dijkstra
            ? new ProtocolParamUpdate(DijkstraProtocolParamUpdate.Read(data, out consumed))
            : babbage
                ? new ProtocolParamUpdate(BabbageProtocolParamUpdate.Read(data, out consumed))
                : new ProtocolParamUpdate(ConwayProtocolParamUpdate.Read(data, out consumed));
        if (consumed != expectedConsumed || consumed <= 0)
        {
            throw CborError.Decode(data, 0, nameof(ProtocolParamUpdate), "complete protocol parameter update map");
        }
        return update;
    }

    private static (bool Babbage, bool Dijkstra, int ItemLength) ScanMap(ReadOnlyMemory<byte> data)
    {
        if (data.IsEmpty || (data.Span[0] >> 5) != 5) { throw CborError.Decode(data, 0, nameof(ProtocolParamUpdate), "map", CborError.Actual(data, 0)); }
        try
        {
            // Common keys have an identical representation. Babbage-only, Conway-only and Dijkstra-only
            // fields select their schema; a Babbage-only field beside either other kind is not a known update in any era.
            CborReader reader = new(data.Span);
            reader.ReadBeginMap();
            int remaining = reader.ReadSize();
            bool isIndefinite = remaining < 0;
            bool babbage = false;
            bool conway = false;
            bool dijkstra = false;
            while (remaining > 0 || (isIndefinite && !reader.Buffer.IsEmpty && reader.Buffer[0] != 0xFF))
            {
                int offset = data.Length - reader.Buffer.Length;
                if (reader.Buffer.IsEmpty || (reader.Buffer[0] >> 5) is not (0 or 1)) { throw CborError.Decode(data, offset, nameof(ProtocolParamUpdate), "integer", CborError.Actual(data, offset)); }
                int key = reader.ReadInt32();
                babbage |= key is 12 or 13 or 14 or 15;
                conway |= key is >= 25 and <= 33;
                dijkstra |= key is >= 34 and <= 56;
                if (babbage && (conway || dijkstra)) { throw CborError.Decode(data, offset, nameof(ProtocolParamUpdate), "one era's update fields", key.ToString(CultureInfo.InvariantCulture)); }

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
            return (babbage, dijkstra, data.Length - reader.Buffer.Length);
        }
        catch (CborException error)
        {
            throw CborError.Wrap(error, data, nameof(ProtocolParamUpdate), "registered union shape");
        }
    }

    internal static bool IsNil(ReadOnlyMemory<byte> raw, int key)
    {
        if (raw.IsEmpty) { return false; }
        CborReader reader = new(raw.Span);
        reader.ReadBeginMap();
        int remaining = reader.ReadSize();
        bool isIndefinite = remaining < 0;
        while (remaining > 0 || (isIndefinite && !reader.Buffer.IsEmpty && reader.Buffer[0] != 0xFF))
        {
            int offset = raw.Length - reader.Buffer.Length;
            if (reader.Buffer.IsEmpty || (reader.Buffer[0] >> 5) is not (0 or 1)) { throw CborError.Decode(raw, offset, nameof(ProtocolParamUpdate), "integer", CborError.Actual(raw, offset)); }
            bool isKey = reader.ReadInt32() == key;
            int valOffset = raw.Length - reader.Buffer.Length;
            if (reader.Buffer.IsEmpty || reader.Buffer[0] == 0xFF) { throw CborError.Decode(raw, valOffset, nameof(ProtocolParamUpdate), "map value", CborError.Actual(raw, valOffset)); }
            if (isKey) { return reader.Buffer[0] is 0xF6 or 0xF7; }
            reader.SkipDataItem();
            remaining -= remaining > 0 ? 1 : 0;
        }
        return false;
    }
}
