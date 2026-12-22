# ED-REF10: three Ed25519 members removed, Verify's length messages

- `Ed25519.Sign` is removed; call `Ed25519.SignWithSeedAndPublicKey` with the same arguments. A key of another length throws with `ParamName` `seedAndPublicKey`, where `Sign` said `expandedPrivateKey`.
- `Ed25519.SignCrypto` is removed; call `Ed25519.SignWithExtendedKey` with the same arguments. The `ParamName` is `extendedKey`, where `SignCrypto` said `expandedPrivateKey`.
- `Ed25519.ExpandedPrivateKeyFromSeed` is removed; call `Ed25519.SeedAndPublicKeyFromSeed`, which returns the same 64 bytes. The `ParamName` is `seed`, where `ExpandedPrivateKeyFromSeed` said `privateKeySeed`.
- Both `Ed25519.Verify` overloads (`byte[]` and `ReadOnlySpan<byte>`) still throw `ArgumentException` with `ParamName` `signature` or `publicKey` for a wrong length; the message is now "Must be 64 bytes, not N." or "Must be 32 bytes, not N.", where it was "Signature size must be 64" or "Public key size must be 32".
- Unchanged: the bytes of every signature and key the members return, and every other `Ed25519` member.
