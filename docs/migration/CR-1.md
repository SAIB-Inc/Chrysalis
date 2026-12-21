# CR-1: Ed25519 scalars of any value, and BLS12-381 input checks

No public member is added or removed and no signature changes; `Bls12381.G1Uncompress` and `Bls12381.G2Uncompress` stay.

## What changed

- `Ed25519.GetPublicKey`, `Ed25519.PublicKeyFromExtendedKey`, `Ed25519.SignWithExtendedKey` and `Ed25519.SignCrypto` now reduce the 32-byte scalar modulo the group order before the base multiplication. T is the least scalar whose top digit, recoded for that multiplication, passes 8 (little-endian: 0x78, thirty bytes of 0x77, 0x87). Before, a scalar at or above T was multiplied as it was and gave a wrong point, and `SignWithExtendedKey` hashed that wrong public key into the signature. A scalar below T gives the same bytes as before. The documentation of `GetPublicKey`, `PublicKeyFromExtendedKey` and `SignWithExtendedKey` now says the scalar may be any value.
- **What this means for funds:** for a key whose scalar is at or above T the old public key, its addresses and its soft child keys (`PrivateKey.Derive` with `DerivationType.Soft`) were derived from a wrong point and its extended-key signatures did not verify; after the fix they change to the right ones; standard keys (mnemonic, cardano-cli, cardano-address) are unchanged.
- Plutus `millerLoop` with an identity operand now evaluates to the GT one, as on the node, where it failed before; `TxBuilder.Complete` can build that spend.
- `bls12_381_G1_uncompress`, `bls12_381_G2_uncompress` and the UPLC text parser now refuse a compressed point whose x (for G2, either part of x) is at or above p, as the node does. Before, x was taken modulo p.
- `Bls12381.G1Add`, `G1Neg`, `G1ScalarMul`, `G1Equal`, `G1Compress`, `MillerLoop` and the G2 twins refuse a 96-byte (G1) or 192-byte (G2) input with `ArgumentException`; before, they read it as affine coordinates, and only `MillerLoop` then checked the point. The output of `G1Uncompress` and `G2Uncompress` is therefore accepted by no other `byte[]` member, `G1Compress` and `G2Compress` included: keep the 48-byte (G1) or 96-byte (G2) compressed form and pass that; no member turns the 96-byte or 192-byte form back into it.
- The isogeny step of hash to group maps a point whose denominator is zero to the identity, as RFC 9380 section 6.6.3 says, instead of throwing `InvalidOperationException`. No input is known to hit it.
