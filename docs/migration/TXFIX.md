# TXFIX: redeemer pointers, metadata, the burn address and Plutus V4 in the transaction builders

## What changed

- `TransactionBuilder` points each redeemer it builds from `RedeemerSet` (an `InputBuilder` input, or `AddMint`, `AddWithdrawal` or `AddCertificate` with a script) at its item's place in the body, in the ledger's order: among all the inputs by transaction id and index, all the policies by id, and all the reward accounts by network, script accounts first, then by hash, as the body stands the first time the transaction or its witness set is built; a later change to the body does not move them. Before, it counted only the items that had a redeemer, so a redeemer pointed at another item when an item without one sorted before it.
- A `RedeemerSet` entry whose input, policy or reward account is not in the body (an input replaced with `SetInputs`, for example) is left out of the transaction, and so is a certificate redeemer whose position is at or past the body's certificate count. When no entry is left, the witness set has no redeemers. Before, such an entry pointed at whichever item held its index.
- `SetMetadata` and `SetAuxiliaryData` replace the labels that `AddMetadata` added before them, as their documentation says. `AddMetadata` after them adds its labels to theirs and keeps the auxiliary data's native and Plutus V1 to V3 scripts; on a label given to both, `AddMetadata`'s value is kept. Before, once `AddMetadata` was used the metadata held only its labels.
- A transaction template computes the auxiliary data hash after its pre-build hooks and redeemer builders have run, so the body's hash covers the metadata they set, also in a template with no metadata of its own. Before, the hash was computed from the template's metadata before the hooks, or not at all.
- `TxBuilder.DeployScript(Script)` puts the script at a burn address on the change address's network: header `0x60` for a testnet change address, `0x61` for mainnet. Before, the burn address was always a mainnet address, which a testnet ledger rejects.
- `TransactionBuilder.BuildWitnessSet()` and `Build()` throw `NotSupportedException` ("Unsupported Plutus version 4.") when a Plutus V4 script was added with `AddPlutusScript`, which still accepts it. Before, the script was written as a Plutus V3 script.

## Unchanged

- `RedeemerBuilder.Build()` called on its own, which counts only the keys the builder holds, and `RedeemerBuilder.UpdateExUnits`, whose index counts the same way (its documentation now says so); redeemers set with `SetRedeemers`, and every redeemer `TxBuilder` builds; the redeemer map of a transaction in which every `RedeemerSet` entry has its item in the body and already pointed at it, and the bytes of `DeployScript` outputs on mainnet.
