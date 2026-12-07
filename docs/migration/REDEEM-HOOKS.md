# REDEEM-HOOKS: template redeemers are built after pre-build hooks

## What changed

- A transaction template builds its generated redeemers (spend, mint and withdrawal redeemer builders and `Redeemer` maps) after every pre-build hook has run. It builds them against the spending inputs, reference inputs, mint and withdrawals that the hooks leave. Before, they were built first: a hook that added an earlier-sorting input, policy or script withdrawal account left a redeemer pointing at another item, or data holding an old index.
- The `InvalidOperationException` "A pre-build hook changed the spending inputs after a spend redeemer was generated." (T4) is gone; such templates now build.
- A redeemer builder receives the builder after the hooks. Its mapping holds the input and reference input indices of the final transaction, and `ResolvedInputs` holds its spending inputs. In that mapping, an input or reference input that a hook removed reads as index 0, as any unknown id does.
- A hook that removes the input of a spend redeemer builder fails the build with an `InvalidOperationException` that names the input's `Id` ("A pre-build hook removed the spending input "<Id>", which has a spend redeemer builder."). Before, the guard above threw for any change to the sorted inputs.
- A pre-build hook no longer sees the template's redeemers in `builder.Redeemers`. If a hook sets a redeemer map (the route `T7.md` gives for vote and proposal redeemers), its entries are kept and the template adds its own for every other key. A redeemer list that a hook sets is kept as it is.

## Unchanged

- The mapping a hook receives, the order of certificates (the template's first), the `KeyNotFoundException` for an input `Id` that has a redeemer builder but no `Utxo` or `UtxoRef`, and `RedeemerSet` entries a hook adds, which are used only when no redeemer map is set.
