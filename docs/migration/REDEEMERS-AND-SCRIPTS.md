# Six members leave the public surface of the transaction builders

Six members of `Chrysalis.Tx` are gone or no longer public. There are no obsolete forwarders: a call to one stops compiling, and what to write instead is below.

| Before | After | What your code sees |
| --- | --- | --- |
| `RedeemerBuilder.Build()` | removed | compile error. It counted only the redeemers the builder held, so its indexes were not the ledger's when the body held other inputs, policies or reward accounts. `TransactionBuilder.Build()` and `BuildWitnessSet()` index the set against the body |
| `RedeemerBuilder.UpdateExUnits(int tag, int index, ExUnits exUnits)` | internal, and takes a `RedeemerTag` | compile error from outside the package. Give the units in the `Redeemers` you pass to `TransactionBuilder.SetRedeemers`, or let `TxBuilder` evaluate them (`UseEvaluator`) |
| `WitnessRequirements.EstimatedWitnessSize()` | removed | compile error. It returned 102 bytes for each key hash, and nothing in the package used it; there is no replacement |
| `WitnessRequirements.HasPlutusScripts` | internal | compile error from outside the package. `ScriptWitnesses` still lists the script witnesses a requirement holds |
| `TransactionValidator.Validate(builder)` | internal | compile error. `TxBuilder` and templates throw `TransactionRuleException` for the rules a transaction breaks |
| `new TransactionTemplateBuilder<Param>()` | `TransactionTemplateBuilder.Create<Param>(provider)` | compile error. The parameterless constructor was implicit and public, and a template builder without its provider could build nothing |

## `RedeemerBuilder.UpdateExUnits`

Its `int tag` parameter is now a `RedeemerTag`. The index still counts only the redeemers of that tag the builder holds, in the order of their keys; it is not the index an evaluator reports for the transaction.

## A spent output's own reference script

`TxBuilder` used the reference script of a spent script output without checking its hash, so an output that carried a different script put that script in the witness set and left the script it needed out. It now looks for the script by its hash in the reference inputs, then in the spent output, then in the scripts you provided with `ProvideScript`, and uses the first that matches. The script it finds in the spent output is a reference script, like one found in a reference input, and stays out of the witness set: the ledger counts the scripts of spent outputs as reference scripts, and refuses a witnessed copy as extraneous.

## The change address

A party flagged `isChange` now receives the change, whatever its name; before, only the party named "change" did, so drop the flag from any party that must not receive it. When several parties give the change, a flagged parameter party wins over the builder's, and among the builder's the last set wins.

## Template certificates

A template now reads its certificate configs right after coin selection, before it chooses collateral, so a config that throws now throws earlier; a certificate without a redeemer no longer gives the transaction collateral.
