using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using SAIB.Cbor;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Types.Cardano.Core.Transaction;

internal static class TransactionEraReader
{
    internal static Transaction Read(ReadOnlyMemory<byte> data, Era era, out int consumed)
    {
        int fields = 0;
        if (era is >= Era.Shelley and <= Era.Dijkstra)
        {
            fields = era == Era.Dijkstra ? ValidateEnvelope(data, 4, 3) : ValidateEnvelope(data, era >= Era.Alonzo ? 4 : 3);
        }
        switch (era)
        {
            case Era.Shelley:
                ShelleyTransaction shelley = ShelleyTransaction.Read(data, out consumed);
                _ = ValidateFields(shelley._field0, era, witnesses: false, shelley.Raw);
                _ = ValidateFields(shelley._field1, era, witnesses: true, shelley.Raw);
                return shelley with { SelectedEra = era };
            case Era.Allegra or Era.Mary:
                AllegraTransaction allegra = AllegraTransaction.Read(data, out consumed);
                _ = ValidateFields(allegra._field0, era, witnesses: false, allegra.Raw);
                _ = ValidateFields(allegra._field1, era, witnesses: true, allegra.Raw);
                return allegra with { SelectedEra = era };
            case Era.Alonzo or Era.Babbage or Era.Conway:
                PostMaryTransaction modern = PostMaryTransaction.Read(data, out consumed);
                _ = ValidateFields(modern._field0, era, witnesses: false, modern.Raw);
                _ = ValidateFields(modern._field1, era, witnesses: true, modern.Raw);
                return modern with { SelectedEra = era };
            case Era.Dijkstra when fields == 3:
                DijkstraTransaction submitted = DijkstraTransaction.Read(data, out consumed);
                _ = ValidateFields(submitted._field0, era, witnesses: false, submitted.Raw);
                _ = ValidateFields(submitted._field1, era, witnesses: true, submitted.Raw);
                return submitted;
            case Era.Dijkstra:
                DijkstraLegacyTransaction legacy = DijkstraLegacyTransaction.Read(data, out consumed);
                ValidateSubmittedFlag(legacy._field2, legacy.Raw);
                _ = ValidateFields(legacy._field0, era, witnesses: false, legacy.Raw);
                _ = ValidateFields(legacy._field1, era, witnesses: true, legacy.Raw);
                return legacy;
            case Era.Byron:
            default:
                throw CborError.Decode(data, 0, nameof(Transaction), "supported transaction era", era);
        }
    }

    // Read(bytes) without an era: three fields are a Dijkstra transaction; four fields are the legacy Dijkstra form when a body key is 23 to 27, a witness key is 8 or an entry
    // of body key 14 is a credential guard rather than a bare key hash, else Conway; a body key of an earlier era is refused with the hint to name the era.
    internal static Transaction ReadInferred(ReadOnlyMemory<byte> data, out int consumed)
    {
        if (CborSerializer.MaxDepth != 0) { CborSerializer.CheckDepth(data, CborSerializer.MaxDepth, nameof(Transaction)); }
        CborReader reader = new(data.Span);
        reader.ReadBeginArray();
        return Read(data, reader.ReadSize() == 3 ? Era.Dijkstra : InferEnvelopeEra(data, reader), out consumed);
    }

    private static Era InferEnvelopeEra(ReadOnlyMemory<byte> data, CborReader reader)
    {
        bool dijkstra = false;
        reader.ReadBeginMap();
        int remaining = reader.ReadSize();
        while (CborViewWalk.HasNext(reader.Buffer, remaining))
        {
            int key = reader.ReadInt32();
            if (key == 6)
            {
                throw CborError.Decode(data, 0, nameof(Transaction), "a Conway or Dijkstra transaction; read an older one by naming its era, as in Transaction.Read(bytes, Era.Mary)", $"body key {key}");
            }
            dijkstra |= key is >= 23 and <= 27 || (key == 14 && HasGuard(reader));
            reader.SkipDataItem();
            remaining -= remaining > 0 ? 1 : 0;
        }
        if (remaining < 0)
        {
            _ = reader.ReadDataItem();
        }
        reader.ReadBeginMap();
        remaining = reader.ReadSize();
        while (CborViewWalk.HasNext(reader.Buffer, remaining))
        {
            dijkstra |= reader.ReadInt32() == 8;
            reader.SkipDataItem();
            remaining -= remaining > 0 ? 1 : 0;
        }
        return dijkstra ? Era.Dijkstra : Era.Conway;
    }

    // An entry of body key 14 (a list or a tag-258 set) that is not a bare byte string is a credential guard.
    private static bool HasGuard(CborReader reader)
    {
        if (!reader.Buffer.IsEmpty && (reader.Buffer[0] >> 5) == 6)
        {
            _ = reader.TryReadSemanticTag(out _);
        }
        reader.ReadBeginArray();
        int remaining = reader.ReadSize();
        while (CborViewWalk.HasNext(reader.Buffer, remaining))
        {
            if ((reader.Buffer[0] >> 5) != 2)
            {
                return true;
            }
            reader.SkipDataItem();
            remaining -= remaining > 0 ? 1 : 0;
        }
        return false;
    }

    internal static TransactionBody ReadBody(ReadOnlyMemory<byte> data, out int consumed) =>
        ReadBody(data, null, out consumed);

    // A body is a map found by its keys: its case follows the era (the caller's, or the keys'), and the union is made from that case's view of the exact bytes.
    // The bytes of a known era were read as a map by the transaction's own field checks; no case is read here.
    internal static TransactionBody ReadBody(ReadOnlyMemory<byte> data, Era? era, out int consumed)
    {
        (Era kind, consumed) = era is { } known ? (known, data.Length) : InferBodyEra(data);
        ReadOnlyMemory<byte> raw = data[..consumed];
        return kind switch
        {
            Era.Conway => new ConwayTransactionBody { _raw = raw, _isView = true },
            Era.Babbage => new BabbageTransactionBody { _raw = raw, _isView = true },
            Era.Byron or Era.Shelley or Era.Allegra or Era.Mary or Era.Alonzo => new AlonzoTransactionBody { _raw = raw, _isView = true },
            Era.Dijkstra => new DijkstraTransactionBody { _raw = raw, _isView = true },
            _ => throw CborError.Decode(data, 0, nameof(TransactionBody), "supported transaction era", era)
        };
    }

    internal static TransactionWitnessSet ReadWitnesses(ReadOnlyMemory<byte> data, out int consumed) =>
        PostAlonzoTransactionWitnessSet.Read(data, out consumed);

    internal static TransactionWitnessSet ReadWitnesses(ReadOnlyMemory<byte> data, Era? era, out int consumed) =>
        era is Era.Dijkstra ? DijkstraTransactionWitnessSet.Read(data, out consumed)
        : era is <= Era.Alonzo ? AlonzoTransactionWitnessSet.Read(data, out consumed) : ReadWitnesses(data, out consumed);

    internal static CborList<PostAlonzoTransactionWitnessSet> ReadConwayWitnessSets(ReadOnlyMemory<byte> data) =>
        CborList<PostAlonzoTransactionWitnessSet>.ReadCore(data, out _, static (item, list) => ValidateFields(item, Era.Conway, witnesses: true, list));

    // The era the keys point to and the length of the body, from one scan to the end of the map; a key from 0 to 63 that appears twice is refused, as the case's own read refuses it.
    private static (Era Era, int Length) InferBodyEra(ReadOnlyMemory<byte> data)
    {
        CborReader reader = new(data.Span);
        reader.ReadBeginMap();
        int remaining = reader.ReadSize();
        ulong seen = 0;
        while (CborViewWalk.HasNext(reader.Buffer, remaining))
        {
            int at = data.Length - reader.Buffer.Length;
            int key = reader.ReadInt32();
            if (key is >= 0 and < 64)
            {
                if ((seen & (1UL << key)) != 0)
                {
                    throw CborError.Decode(data, at, nameof(TransactionBody), "unique field key", key);
                }
                seen |= 1UL << key;
            }
            if (reader.Buffer.IsEmpty || reader.Buffer[0] == 0xFF)
            {
                throw CborError.Decode(data, data.Length - reader.Buffer.Length, nameof(TransactionBody), "map value");
            }
            reader.SkipDataItem();
            remaining -= remaining > 0 ? 1 : 0;
        }
        RequireBodyKeys(seen, data, data.Length - reader.Buffer.Length, nameof(TransactionBody));
        if (remaining < 0)
        {
            _ = reader.ReadDataItem();
        }
        // Shared-key bodies read as Conway, the superset; a newer-only key selects its era; a body with key 6 and no key from 19 to 22 reads as Babbage with a key from 16 to 18, else Alonzo.
        Era era = HasKeyIn(seen, 23, 27) ? Era.Dijkstra
            : (seen & (1UL << 6)) != 0 && !HasKeyIn(seen, 19, 22) ? (HasKeyIn(seen, 16, 18) ? Era.Babbage : Era.Alonzo) : Era.Conway;
        return (era, data.Length - reader.Buffer.Length);
    }

    private static bool HasKeyIn(ulong seen, int first, int last) => (seen & (((1UL << (last - first + 1)) - 1) << first)) != 0;

    // A body without its inputs (key 0), outputs (key 1) or fee (key 2) is refused where it is read, at the first one missing, not at its getter.
    private static void RequireBodyKeys(ulong seen, ReadOnlyMemory<byte> buffer, int offset, string path)
    {
        for (int key = 0; key < 3; key++)
        {
            if (!HasKeyIn(seen, key, key))
            {
                string field = key switch { 0 => "Inputs", 1 => "Outputs", _ => "Fee" };
                throw CborError.Decode(buffer, offset, $"{path}.{field}", "required field", "missing");
            }
        }
    }

    // Returns the number of fields: `expected`, or `alternative` when one is given and found (the Dijkstra submitted forms have 3 or 4).
    private static int ValidateEnvelope(ReadOnlyMemory<byte> data, int expected, int alternative = -1)
    {
        CborReader reader = new(data.Span);
        reader.ReadBeginArray();
        int size = reader.ReadSize();
        if (size == -1)
        {
            size = 0;
            while (size <= expected && !reader.Buffer.IsEmpty && reader.Buffer[0] != 0xFF)
            {
                reader.SkipDataItem();
                size++;
            }
        }
        if (size != expected && size != alternative)
        {
            throw CborError.Decode(data, 0, nameof(Transaction), alternative < 0 ? $"transaction envelope of {expected} fields" : $"transaction envelope of {alternative} or {expected} fields", size);
        }
        return size;
    }

    // The ledger's submitted form with a flag (`[body, witnesses, flag, auxiliary data]`) takes `true` only; a node reads the flag as a bool and fails on `false`.
    private static void ValidateSubmittedFlag(ReadOnlyMemory<byte> flag, ReadOnlyMemory<byte> transaction)
    {
        if (flag.Span is [0xF5])
        {
            return;
        }
        int at = transaction.Span.Overlaps(flag.Span, out int offset) ? offset : transaction.Length - flag.Length;
        throw CborError.Decode(transaction, at, nameof(Transaction), "validity flag true in a submitted Dijkstra transaction", $"0x{flag.Span[0]:X2}");
    }

    private static int ValidateFields(ReadOnlyMemory<byte> data, Era era, bool witnesses, ReadOnlyMemory<byte> transaction)
    {
        int origin = transaction.Length - data.Length;
        if (transaction.Span.Overlaps(data.Span, out int fieldOffset))
        {
            origin = fieldOffset;
        }
        try { return ValidateFieldMap(data, era, witnesses, transaction, origin); }
        catch (CborException error)
        {
            throw CborError.Wrap(error, data, witnesses ? "Transaction.Witnesses" : "Transaction.Body", "map with integer field keys", origin);
        }
    }

    private static int ValidateFieldMap(ReadOnlyMemory<byte> data, Era era, bool witnesses, ReadOnlyMemory<byte> transaction, int origin)
    {
        CborReader reader = new(data.Span);
        reader.ReadBeginMap();
        int remaining = reader.ReadSize();
        uint seen = 0;
        while (CborViewWalk.HasNext(reader.Buffer, remaining))
        {
            int at = origin + data.Length - reader.Buffer.Length;
            int key = reader.ReadInt32();
            bool allowed = witnesses
                ? key >= 0 && key <= (era switch { Era.Byron or Era.Shelley or Era.Allegra or Era.Mary => 2, Era.Alonzo => 5, Era.Babbage => 6, Era.Conway => 7, Era.Dijkstra => 8, _ => -1 })
                : IsBodyKey(key, era);
            if (!allowed)
            {
                throw CborError.Decode(transaction, at, witnesses ? "Transaction.Witnesses" : "Transaction.Body", $"field key valid for {era}", key);
            }
            uint bit = 1U << key;
            if ((seen & bit) != 0)
            {
                throw CborError.Decode(transaction, at, witnesses ? "Transaction.Witnesses" : "Transaction.Body", "unique field key", key);
            }
            if (witnesses && era >= Era.Conway && !IsNonemptyWitnessCollection(reader, key, era))
            {
                throw CborError.Decode(transaction, origin + data.Length - reader.Buffer.Length, "Transaction.Witnesses",
                    era == Era.Dijkstra && key == 5 ? "nonempty map of redeemers (the list form is not valid in Dijkstra)" : $"nonempty witness collection for key {key}");
            }
            seen |= bit;
            reader.SkipDataItem();
            remaining -= remaining > 0 ? 1 : 0;
        }
        if (!witnesses)
        {
            RequireBodyKeys(seen, transaction, origin + data.Length - reader.Buffer.Length, "Transaction.Body");
        }
        if (remaining < 0)
        {
            _ = reader.ReadDataItem();
        }
        return data.Length - reader.Buffer.Length;
    }

    private static bool IsNonemptyWitnessCollection(CborReader reader, int key, Era era)
    {
        // Sets may carry tag 258. Redeemers (key 5) can be an array or a map; from Dijkstra on, a map only.
        if (key != 5 && !reader.Buffer.IsEmpty && (reader.Buffer[0] >> 5) == 6 &&
            (!reader.TryReadSemanticTag(out ulong tag) || tag != 258)) { return false; }
        if (reader.Buffer.IsEmpty) { return false; }
        int major = reader.Buffer[0] >> 5;
        if (major == 4 && (key != 5 || era < Era.Dijkstra)) { reader.ReadBeginArray(); }
        else if (key == 5 && major == 5) { reader.ReadBeginMap(); }
        else { return false; }
        int count = reader.ReadSize();
        return CborViewWalk.HasNext(reader.Buffer, count);
    }

    private static bool IsBodyKey(int key, Era era) => key switch
    {
        (>= 0 and <= 5) or 7 => true,
        6 => era < Era.Conway,
        8 => era >= Era.Allegra,
        9 => era >= Era.Mary,
        11 or 13 or 14 or 15 => era >= Era.Alonzo,
        16 or 17 or 18 => era >= Era.Babbage,
        >= 19 and <= 22 => era >= Era.Conway,
        >= 23 and <= 27 => era >= Era.Dijkstra,
        _ => false
    };
}
