# Core extension members renamed, merged and moved onto their types

## Summary

Members of the `Chrysalis.Codec` extensions took one name for one meaning. The script members of a
witness set and of auxiliary data lose their `Set` suffix, header, governance and Byron members take
the name of the field they read, the dictionary conversions of a value share the name
`ToDictionary()`, the two redeemer conversions become one `Entries()`, and three factory methods move
onto the type they build. Every call below needs `using Chrysalis.Codec;`. Three behaviours also
change (last section).

## Which members changed

| Type | Before | After |
|---|---|---|
| `TransactionWitnessSet` | `VKeyWitnessSet`, `NativeScriptSet`, `BootstrapWitnessSet`, `PlutusV1ScriptSet` to `PlutusV4ScriptSet` | `VKeyWitnesses`, `NativeScripts`, `BootstrapWitnesses`, `PlutusV1Scripts` to `PlutusV4Scripts` |
| `AuxiliaryData` | `NativeScriptSet`, `PlutusV1ScriptSet` to `PlutusV4ScriptSet` | `NativeScripts`, `PlutusV1Scripts` to `PlutusV4Scripts` |
| `TransactionBody` | `CollateralChange` | `CollateralReturn` |
| `TransactionBody` | `GetVotingProcedures()` | property `VotingProcedures`, an `IReadOnlyDictionary<Voter, GovActionIdVotingProcedure>?` |
| `BlockHeaderBody` | `IssuerVKey`, `VrfKey`, `BlockBodySize`, `BlockBodyHash` | `IssuerVkey`, `VrfVkey`, `BodySize`, `BodyHash` |
| `NativeScript` | `AddressKeyHash` | `KeyHash` |
| `GovAction` | `GovActionId` | `ActionId` |
| `DRep` | `KeyHash` | `Hash` |
| `ByronMainBlock` | `Slot` | `SlotInEpoch` |
| `Block` | `InvalidTransactions`, a property that is `null` for a Byron block | `InvalidTransactions()`, a method that returns an empty list for a Byron block |
| `Block` | `Era` of type `Era` | `Era` of type `Era?`: `null` for the Shelley-to-Alonzo block |
| `Anchor` | `Url()`, which throws `UriFormatException` | `ToUri()`, a `Uri?` that is `null` when `Url` is not an absolute URI |
| `TransactionOutput` | `T? InlineDatum<T>()` | `bool TryGetInlineDatum<T>(out T datum)`: `false` when there is no inline datum |
| `Redeemers` | `ToList()` and `ToDict()` | `Entries()`, an `IReadOnlyList<RedeemerEntry>` |
| `OutputValue` | `MultiAsset()` | `ToDictionary()`, a `Dictionary<string, TokenBundleOutput>` |
| `MultiAssetOutput` | `ToDict()` | `ToDictionary()` |
| `TokenBundleOutput` | `ToDict()` | `ToDictionary()`, a `Dictionary<string, ulong>` |
| `TokenBundleMint` | `Value()` | `ToDictionary()`, a `Dictionary<string, long>` |

`Entries()` returns the list form of the redeemers as it is and the map form as one entry per key,
in wire order. A dictionary of the map form is `map.Value.ToDictionary()` on a `RedeemerMap`.

## Static members now on their type

| Before | After |
|---|---|
| `ByronAddressExtensions.FromBase58(text)` | `ByronAddress.FromBase58(text)` |
| `DatumOptionExtensions.InlineDatumFrom(value)` | `InlineDatumOption.From(value)` |
| `ValueExtensions.FromPolicyMap(lovelace, byPolicy)` | `OutputValue.FromPolicyMap(lovelace, byPolicy)` |

The wallet's `Address.FromBase58` is another type and does not change.

## What you write instead

```csharp
// before
MyDatum? datum = output.InlineDatum<MyDatum>();
var assets = value.MultiAsset();
var minted = mint.Value();

// after
if (output.TryGetInlineDatum<MyDatum>(out MyDatum? datum)) { /* use datum */ }
var assets = value.ToDictionary();
var minted = mint.ToDictionary();
```

## Behaviour changes

- `UnknownEra.Read` and `UnknownEra.Validate` refuse a bad era envelope with `CborDecodeException`,
  which carries the offset and the type path `UnknownEra`. It derives from `FormatException`, so
  `catch (FormatException)` still works; before, the exception was a plain `FormatException`.
- `OutputValue.QuantityOf(policyIdHex, assetNameHex)` returns `null` for a hex string that is not
  valid; before, it threw `FormatException`.
- `WithToken` (the hex and the `byte[]` overloads) with an amount of 0 returns the value unchanged;
  before, it stored a zero amount, which wrote different bytes.
- The `NotSupportedException` that `KeyHash`, `N` and `Slot` throw for a native script of another
  kind, `VrfResult` for a Shelley-to-Alonzo header body and `Header` for a Byron block now names the
  member; the exception type is the same.
