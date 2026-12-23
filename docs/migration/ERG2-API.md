# ERG2-API: public members that nothing outside the repository needs

These members are hidden, made internal or removed, and the generated `GetAddress` takes a credential. Nothing else changes.

- Hidden from IntelliSense with `[EditorBrowsable(EditorBrowsableState.Never)]`, still public because generated code lands in your assembly and calls them: `CborError`, `IndefiniteStateTracker`, `GenericSerializationUtil`, `CborCodecCache` and `CborPrimitiveReaders`.
- `BlockWithEraValidator` and `ByronMainBlockValidator` are internal; the generator finds validators through `ICborValidator<T>`, so no call changes.
- `CborItemCursor` is internal; generated code never names it, so no call changes.
- The three `GetAddress` overloads of a generated validator are one, `GetAddress(NetworkType network, Credential? stake = null)`, with `Credential` from `Chrysalis.Codec.Types.Cardano.Core.Transaction`. No stake credential gives the enterprise address as before. Before: `GetAddress(network, stakeKeyHash)` and `GetAddress(network, stakeScriptHash, isStakeScript)`; after: `GetAddress(network, Credential.Create(0, new Hash28(stakeKeyHash)))`, or type `1` for a script stake (the old `isStakeScript` flag). `MainnetAddress` and `TestnetAddress` stay.
- `Bls12381` (`Chrysalis.Crypto.Bls12381`) is internal: only the Plutus builtins call it.
- `CekMachine.EnableDebugCounters()` and `CekMachine.DebugCounters` are internal.
- `TermTag` is internal; its values stay 0 to 9 in the same order.
- `Bip32Util.Add28Mul8(byte[], byte[])`, `Add256Bits(byte[], byte[])`, `PointOfTrunc28Mul8(byte[])` and `Le32(ulong)` are removed; derive keys with `PrivateKey.Derive` and `PublicKey.Derive`.
- `ICoseMessage` is removed and `CoseSign1` no longer implements it; `CoseMessageExtensions.ToCip8Format` is now `ToCip8Format(this CoseSign1 message)`, so `signed.ToCip8Format()` on a `CoseSign1` compiles as before.
