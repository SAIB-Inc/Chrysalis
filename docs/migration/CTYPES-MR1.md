# Transaction input IDs, Conway witnesses, and mint quantities

`TransactionInput.Read` and `TransactionInput.Create` require a 32-byte transaction ID. A byte string of any other logical length, including one split into chunks, throws `CborValidationException`. For a lazy input list, validation happens when you read the item, not when you read the block header or the list count.
The UTxO-by-input query list and the UTxO result dictionary read their inputs eagerly, so a wrong-length ID in a query item or result key throws when you read the container.

The input tuple must also have exactly two fields. A direct `TransactionInput.Read` on a wrong-arity array now throws `CborDecodeException` at the array head. Previously an empty array raised the low-level `SAIB.Cbor.CborException`, and extra fields could be left unread. `CborSerializer.Deserialize<TransactionInput>` already wrapped low-level reader failures as `CborDecodeException`; it now reports the arity error at the head too.

When reading a transaction explicitly as Conway, or accessing `ConwayBlock.TransactionWitnessSets`, omit a witness key if it has no entries. A present key must hold a nonempty collection. An empty list, an empty redeemer map, or a present CBOR `null` or `undefined` value now throws `CborDecodeException`. The Conway block getter also rejects unknown or duplicate witness-map keys, even if every collection is nonempty and you only request the list count. Reading just the block header still does not inspect witnesses. Babbage still accepts an empty witness list.
On explicit-era reads from Shelley through Conway, if the reader cannot read the body or witnesses as a map with integer keys, `CborDecodeException` now reports `ITransaction.Body` or `ITransaction.Witnesses`, expects `map with integer field keys`, and gives the reader position within the transaction instead of a generic transaction-envelope error.

## Before

```csharp
ulong quantity = mint.TokenBundleByPolicyId(policyId)![assetName]; // A burn of 5 wrapped to 18446744073709551611.
```

## After

```csharp
long quantity = mint.SignedTokenBundleByPolicyId(policyId)![assetName]; // A burn of 5 is -5.
```

`TokenBundleByPolicyId` still returns unsigned output quantities, but **throws `OverflowException`** if the selected mint bundle contains a burn. Both lookups return `null` for malformed hex or an absent policy, and keep the last value for duplicate keys.
