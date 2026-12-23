# Generated `Create` writes null fields and indefinite lists as `Write` does

- Generated `Create` now writes a null `[CborNullable]` field of a list, map or constr as CBOR null, and a `[CborIndefinite]` list in the indefinite form (`9F…FF`), as `Write` does.
- The Cardano types now mark every `T / null` slot. `TxBuilder.AddRegisterDRep` and `AddUpdateDRep` without an anchor now write `[16, cred, coin, null]` and `[18, cred, null]`; transaction bytes and ids differ from before, and only the new ones are valid on the ledger.
- Blueprint tuple datums built with `Create` now write `9F…FF`, as Aiken does; their bytes and hashes change.
- To spend an output locked by the hash of a datum an older `Create` built, supply the original datum bytes (for example `Read` from the stored bytes), not a datum rebuilt with `Create`.
- Your own list and map types: add `[CborNullable]` where a field must stay present when null.
- Your own record struct with a list or map property marked `[CborDefinite]` or `[CborIndefinite]`: before, the property's getter returned the items whichever form the bytes held; now it throws `CborDecodeException` when they hold the other form.
- `ReplyNextTx` is no longer `[CborNullable]`; an empty reply writes `[6]`.
