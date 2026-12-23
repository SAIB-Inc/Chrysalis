# Removed members that nothing used

These public members were never used by the library or its samples and are gone in 2.0.0. Each line says what to write instead.

## Codec

- `NativeScript.KeyHash`, `NativeScript.N` and `NativeScript.Slot` (the three that threw `NotSupportedException` for the wrong script type): match the script type and read its own member, `ScriptPubKey.KeyHash`, `ScriptNOfK.N`, `InvalidBefore.Slot` or `InvalidHereafter.Slot`.
- `ByronMainBlock.ProtocolMagic`, `ByronEbBlock.ProtocolMagic`: read `block.Header.ProtocolMagic`.
- `ByronMainBlock.ByronTransactions`: read `block.Body.TxPayload`.
- `GetRefund(this Certificate, ulong keyDeposit, ulong poolDeposit)` loses `poolDeposit`, which it never read: call `GetRefund(keyDeposit)`.

## Tx

- `InputOptions<T>.MinAmount`, `InputOptions<T>.Datum`, `MintOptions<T>.Id` and `WithdrawalOptions<T>.Id`: nothing read them, so setting them never changed a transaction. Delete the assignment (an input's `Id` and an output's `Datum` stay).
- `Redeemer<T>.Index`: the builder takes a redeemer's index from the place of its target in the body, never from this property. `new Redeemer<T>(tag, index, data, exUnits)` is now `new Redeemer<T>(tag, data, exUnits)`.
- `TransactionBuilderExtensions.ComputeScriptExecutionFee`: call `FeeEngine.ScriptFee(builder.Redeemers, builder.ProtocolParams!)`.

## Placeholder units

A transaction built without script evaluation now carries the same placeholder units (14,000,000 memory, 10,000,000,000 steps) for every redeemer made by `SetRedeemerBuilder`. Mint redeemers carried 98,397 and 25,938,682 and withdrawal redeemers 1,648,071 and 497,378,507, so the redeemer bytes of such a transaction differ from 1.x.
