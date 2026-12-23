# A2-TRANSACTION: one general `Transaction`

`TxBuilder.Complete()` is now `CompleteAsync()` and, like `TransactionBuilder.Build()`, returns a `Transaction`, so code that declared the result as `PostMaryTransaction` declares `Transaction` (or uses `var`) and reads `tx.Body` and `tx.Witnesses` from it. `body.Mint()` and `body.Withdrawals()` are properties that return a `CborMap`: the keys of `Mint` are `PolicyId` values, no longer hex strings, and `ToDictionary()` on the map gives a dictionary. `VotingProcedures()` is `GetVotingProcedures()` and `RequiredTopLevelGuards` is `GetRequiredTopLevelGuards()`, `Sign(List<VKeyWitness>)` is `AddWitnesses`, evaluators take a `Transaction` and a token, and `Transaction` values are equal only for the same case, era and bytes. A template input config whose Id is `"fee"` is refused at build.

This note replaces what `C6.md` says of `RequiredTopLevelGuards` and what `X19.md` says of `Withdrawals()`, `Mint()` and `VotingProcedures()`; those two notes stay as they are, as history.

## Complete and Build

```csharp
// Before
PostMaryTransaction tx = await builder.Complete();

// After
Transaction tx = await builder.CompleteAsync(cancellationToken);
```

The token is optional and reaches the provider calls and the evaluator. A method group such as `builder.Complete` passed as a `Func<Task>` needs a lambda now, as the method has a parameter. The message of the missing change address now ends `Call SetChangeAddress() before CompleteAsync().`

## Evaluators

`TxBuilder.UseEvaluator`, `TransactionTemplateBuilder<T>.UseEvaluator` and the function `Blockfrost.CreateEvaluator()` returns take `Func<Transaction, IReadOnlyList<ResolvedInput>, CancellationToken, Task<IReadOnlyList<EvaluationResult>>>`; the first parameter was `PostMaryTransaction` and there was no token.

## Reading and members of a transaction

`Transaction` has `Body`, `Witnesses`, `AuxiliaryData`, `Size`, `Id`, `ToCbor()` and `ToCborHex()`. `Id` hashes the body on every read and allocates nothing; store it if you need it twice. A default `Transaction` throws on each of them.

`Transaction.Read(bytes)` is for Conway and Dijkstra transactions; read an older one by naming its era, as in `Transaction.Read(bytes, Era.Mary)`. It used to throw for every input. It tells the two apart by the bytes: a transaction of three fields is Dijkstra; one of four fields is the legacy Dijkstra form when a body key is 23 to 27, a witness key is 8, or an entry of body key 14 is a credential guard rather than a bare key hash, and Conway otherwise. It cannot tell the older eras apart: a Shelley to Mary transaction is also a three-field envelope whose body keys Dijkstra allows, so it reads as Dijkstra, and an Alonzo or Babbage one without body key 6 reads as Conway. A body with key 6 is refused with the hint to name the era. `Read(bytes, era)` is unchanged.

`Equals` and `GetHashCode` now take the era the transaction was read under: two values are equal when they hold the same case, the same era and the same bytes, so `Read(bytes, Era.Babbage)` and `Read(bytes, Era.Conway)` over the same memory differ.

## Body members

| Before | After |
| --- | --- |
| `Dictionary<RewardAccount, ulong>? Withdrawals()` | property `CborMap<RewardAccount, ulong>? Withdrawals` |
| `Dictionary<string, TokenBundleMint>? Mint()` | property `CborMap<PolicyId, TokenBundleMint>? Mint` |
| `Dictionary<Voter, GovActionIdVotingProcedure>? VotingProcedures()` | `IReadOnlyDictionary<Voter, GovActionIdVotingProcedure>? GetVotingProcedures()` (builds a new dictionary on each call) |
| property `Dictionary<Credential, RequiredGuardDatum>? RequiredTopLevelGuards` | `IReadOnlyDictionary<Credential, RequiredGuardDatum>? GetRequiredTopLevelGuards()` (builds a new dictionary on each call) |

## Signing and the new extensions

`Sign(List<VKeyWitness>)` is `AddWitnesses(IEnumerable<VKeyWitness>)`; it signs nothing, and a witness whose key is present takes the place of the first one of that key. `Sign(PrivateKey)` and `Sign(params PrivateKey[])` keep their names, docs and behaviour. New: `CreateWitness(PrivateKey)` makes the witness without adding it; `GetOutputUtxos()` gives each output as the UTxO (transaction id, index) it creates; `MissingSigners(IReadOnlyCollection<ResolvedInput>)` gives the key hashes the transaction needs and does not carry yet, and throws `ArgumentException` for an input with no resolved output or at a Byron address, `InvalidOperationException` for a Dijkstra or legacy Dijkstra transaction (as `AddWitnesses` does), and `NotSupportedException` for a genesis key delegation or a move-instantaneous-rewards certificate.

## Input Id "fee"

The Id `"fee"` belongs to the template. A template input config that takes it now throws `InvalidOperationException` at build, naming the Id; give the input another Id.
