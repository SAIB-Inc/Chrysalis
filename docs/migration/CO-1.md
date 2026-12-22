# Codec types and readers

`CborNull` reads and writes the CBOR null byte, key 14 of a Babbage protocol parameter update is a protocol version pair, and several readers and sums that answered wrongly now answer or refuse.

## New

- `MetadatumIntLong.WideValue`, the integer as an `Int128`: it answers for a negative integer below `long.MinValue`, where `Value` throws.

## What your code meets

- `CborNull` is the byte `F6` both ways, inside a `CborPrimitive`, `CborArray` or `CborMap` too. `CborNull.IsNull` and `CborNull.Create(bool)` are gone: use `new CborNull()`.
- `BabbageProtocolParamUpdate.ProtocolVersionMajor` and `ProtocolVersionMinor` are gone: use `ProtocolVersion` (key 14, a `Major` and `SequenceNumber` pair). Key 15 has no member; its bytes stay in `Raw`.
- `OperationalCert` and `ProtocolVersion` of a Shelley-to-Alonzo header body are built from its own fields and no longer throw; `VrfResult` still does.
- A `CborLabel` made from an `int` holds a `long`, as a decoded one does, so the two are equal; its `Value` is never a boxed `int`.
- `PoolKeyHash` of a `PoolRegistration` or `PoolRegistrationWithBlsKey` is its `Operator`, no longer null.
- A transaction body in an indefinite map with no break byte is refused as a `CborDecodeException`, not read.
- `WithToken` and `Merge` throw `OverflowException` when a lovelace or token sum exceeds `ulong.MaxValue`; before, the sum wrapped.
