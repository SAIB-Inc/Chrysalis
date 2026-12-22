# The transaction builders agree

`TransactionBuilder` (low level), `TxBuilder` and `TransactionTemplateBuilder<T>` now name and behave alike. Old names are gone, with no obsolete forwarders; a call to one stops compiling and the new name is below.

| Before | After | What your code sees |
| --- | --- | --- |
| `TransactionBuilder.SetTtl(slot)` | `SetValidTo(slot)` | rename |
| `TransactionBuilder.SetValidityIntervalStart(slot)` | `SetValidFrom(slot)` | rename |
| `TransactionBuilder.TimeToLive` | `ValidTo` (`ulong?`) | rename; the body's own `TimeToLive` field keeps its name |
| (none) | `TransactionBuilder.ValidFrom` (`ulong?`) | reads the start back |
| `TxBuilder.SetValidUntil(slot)` | `SetValidTo(slot)` | rename |
| `TransactionTemplateBuilder<T>.SetPreBuildHook(hook)` | `AddPreBuildHook(hook)` | rename |
| `TransactionTemplateBuilder<T>.AddMetadata(config)` | `SetMetadata(config)` | rename; it replaces what was set before |
| `TransactionTemplateBuilder<T>.AddNativeScript(builder)` | `SetNativeScript(builder)` | rename; it replaces what was set before |
| a template's `SetValidFrom(0)` wrote no start | writes a start of slot 0 | the body carries `ValidityIntervalStart = 0` |
| `TxBuilder` had no certificate intent | `TxBuilder.AddCertificate(certificate)` and `AddCertificate(certificate, script, redeemer)` | new; a `PoolRegistration` given here pays its deposit |
| redeemers as `PlutusData` only | `ICborType` overloads of `TransactionBuilder.AddCertificate`, `AddWithdrawal`, `AddMint` and `InputBuilder.PlutusScript`, `PlutusScriptInlineDatum`, `PlutusScriptRef` | new overloads; a `PlutusData` argument still picks the `PlutusData` form |
| template had no selector or fee settings | `UseCoinSelector`, `SetFeePadding`, `SetMinimumFee` on `TransactionTemplateBuilder<T>` | new; the selector reaches both selections, and all three reach the finalizer |
| (none) | `TxBuilder.CompleteAsync(TransactionBuilder draft, CancellationToken)` | new; see below |
| `Script evaluation failed: mint:0 (script=<16 hex>...)`, all traces | `(script=<56 hex>)`, then `; traces:` and the last three traces, a control character as `\uXXXX`, cut at 200 characters | the text of a failed script |

## The template delegate takes a token

`TransactionTemplate<T>` is now `(T parameter, CancellationToken cancellationToken = default)`. Calling `template(x)` compiles as before. A hand-written template method or lambda must take the second parameter. The token reaches every provider call of the template and its finalizer.

## Completing a draft

`TxBuilder.CompleteAsync(draft)` starts from a `TransactionBuilder` draft and adds the `TxBuilder`'s own intents, selection, fee, change, collateral and script evaluation on top. The draft is consumed: do not reuse it.

- Inputs, reference inputs and collateral inputs of the draft are resolved from the `TxBuilder`'s own UTxOs, else fetched once from the provider; one the provider does not know is refused by name. A draft input leaves the selection pool.
- Redeemers go by target (an input, policy, account or certificate), so selection that adds a smaller-sorting input does not shift them. Units already evaluated are kept.
- A draft output marked as change is cleared of the mark and stays as written; change goes to the `TxBuilder`'s change address.
- The draft's fee, collateral total and collateral return are replaced; its collateral inputs become the collateral pool. Its protocol parameters, when set, price the whole call.
- Refused before any provider call: a vkey or bootstrap signature, redeemers set with `SetRedeemers` (by index), an input or reference input that the `TxBuilder` names too, and collateral (inputs, total or return) on a draft that runs no script.

## Providers

A provider that leaves `ICardanoDataProvider.NetworkType` unassigned is the implementer's, not a Chrysalis default: every built-in provider takes its network as a required argument (A1-EDGES.md, Providers take the network).
