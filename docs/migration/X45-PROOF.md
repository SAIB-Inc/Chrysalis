# X45-PROOF: the Byron header's extra proof is a `Hash32`

## Summary

`ByronBlockExtraData.ExtraProof` is a `Hash32` instead of a `CborEncodedValue`. The Byron schema
gives the field as a bare 32-byte hash. A value built with `Create` now writes it that way;
before, the fresh bytes carried a tag 24 the schema does not have.

## Before / after

| Before | After |
|---|---|
| `extra.ExtraProof.Value.Span` | `extra.ExtraProof.AsSpan()` |
| `Convert.ToHexStringLower(extra.ExtraProof.Value.Span)` | `extra.ExtraProof.ToString()` |
| `ByronBlockExtraData.Create(version, software, attributes, new CborEncodedValue(proof))` | `ByronBlockExtraData.Create(version, software, attributes, new Hash32(proof))` |

Search pattern: `\.ExtraProof\b`.

## Behaviour changes

- A fresh `ByronBlockExtraData` ends in `58 20` and the 32 bytes. Before, it ended in
  `D8 18 58 20` and the 32 bytes.
- Reading `ExtraProof` from a record whose proof is not 32 bytes throws `CborValidationException`.
  Before, any length was returned.
- The era-less `Block.Read` now needs a byte string at that position to read a Byron main block,
  where any item matched before.
- A header read from a block keeps its bytes, as before: only the member's type and fresh
  values change.
