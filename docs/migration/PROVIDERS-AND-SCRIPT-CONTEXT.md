# Two script-context overloads merge, and the provider plumbing becomes internal

Five public members of `Chrysalis.Tx` change. A call to a removed overload still compiles; a reference to one of the three types does not.

| Before | After | What your code sees |
| --- | --- | --- |
| `ScriptContextBuilder.BuildTxInfoV3(body, witnessSet, utxos, slotConfig)` and `BuildScriptContextV3(txInfo, redeemer, sortedInputs, sortedMint, certificates, sortedWithdrawals, sortedVoters, proposals, lookupTable)` | removed; the remaining `BuildTxInfoV3(..., slotConfig, int protocolVersion = latest)` and `BuildScriptContextV3(..., lookupTable, int protocolVersion = latest)` take over | source that calls the removed forms compiles unchanged; code compiled against them must be rebuilt (binary break) |
| `ProviderHttp`, `ProviderValues`, `ResolvedInputSet` | internal | compile error from outside the package. They are the plumbing the Blockfrost, Koios, Kupmios, Ouroboros and UtxoRpc providers share; only those assemblies, the test assemblies and the benchmarks see them |

## An empty address

An empty address in a resolved input or an output now throws `InvalidOperationException` ("Invalid address") when a script context is built; before it was translated to an empty `Constr 0 []`.

For a spent output at a Byron address, `FindScript` and `EvaluateTx` now throw `InvalidOperationException` ("A Byron address cannot be translated to a Plutus address."); before, the message was "Unknown output type".

## Kupmios requests

`GetUtxosAsync` and `GetUtxosByOutRefsAsync` send at most five requests at a time, in batches; before, one request per pattern or reference went out at once, however many you asked for. The results and their order are the same.

## Kupmios certificate check

A `Kupmios` built without a handler now checks certificate revocation on both its Kupo and its Ogmios client, as `Blockfrost` and `Koios` already did; before, neither client checked. A handler you pass is used as given.
