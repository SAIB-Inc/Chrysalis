# SAIB.Cbor 3.2.0 and SAIB.Blake2Fast 4.0.1

## Dependencies
- Chrysalis now uses `SAIB.Cbor` 3.2.0 and `SAIB.Blake2Fast` 4.0.1, both on nuget.org. A direct reference to either should use the same version.
- `SAIB.Blake2Fast` 4.0.1 names its assembly `SAIB.Blake2Fast` and signs it with a new key (public key token `08a0484c0e6064e0`). The `Blake2Fast` namespace and every hash are unchanged. Update anything that names the assembly: binding redirects, `InternalsVisibleTo`, trimming descriptors, reflection by assembly name.

## Stricter reads
- A text string that is not valid UTF-8 is an error. Before, it was read with U+FFFD in place of the bad bytes.
- Every chunk of an indefinite-length byte or text string must be a definite-length string of the same kind; a text chunk must be valid UTF-8.
- A malformed break and the reserved headers `FD` and `FE` are refused.
- Through `CborSerializer` these are `CborDecodeException`; a generated `Read` called directly can throw `SAIB.Cbor.CborException`.

## Trimming and AOT
- SAIB.Cbor's reflection-based APIs now carry trimming and AOT warnings. Chrysalis's generated readers and writers do not use them.
