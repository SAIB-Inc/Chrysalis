# Known issues

## Very deep Plutus data types

A Plutus data type you define that contains itself directly (a blueprint tree such as `Leaf | Node(Tree, Tree)`, a linked chain, or a record with a field of its own type) is now read and written at any nesting depth, and a malformed value that deep raises a decode error instead of ending the process: when the stack runs low, the work continues on another thread. What remains:

- C#'s own record equality, `GetHashCode` and `ToString` on a very deep value take one call level per nesting level, and the generator does not own those members. Compare, hash or print only values of a depth you know, or compare their encoded bytes.
- A type that reaches itself only through another type (`A` holds `B`, `B` holds `A`) is not recognised: it is read and written one call level per nesting level, as before.
- The Plutus program and term records (`Program<TBinder>`, `Term<TBinder>` and its cases) keep the `Equals`, `GetHashCode` and `ToString` that the compiler writes, which take one call level per nested term; nothing in the library calls them. A script decoded from untrusted bytes can nest about 32,000 terms in 16 KB of flat encoding, so compare, hash or print only terms of a depth you know, or compare the script bytes.
- `MissingSigners` and the builder refuse a native script the transaction needs with a part inside more than 64 lists, even one you wrote yourself, and below that the time of `MissingSigners` still grows with the size and the nesting of the scripts a transaction runs. A service that calls it on untrusted transactions should cap the size of the transactions it accepts, and of the reference scripts their inputs bring.
- A union with a hand-written reader keeps that reader's own limit, and its generated writer keeps one call level per level for a value built in code.
- A type that nests through `CborList<T>` or `CborOption<T>` is read lazily, but a deep value of it built in code is still written one call level per nesting level.
- Writing a value built in code used under 288 (chain), 576 (tree) and 192 (self record) bytes a level at a maximum-size transaction's 5,460, 2,730 and 8,191 levels on a 1.5 MB thread; a write moves to another thread under the same condition as a read. A chain built in code and written at 5,460 levels stayed on its 1.5 MB thread; a value that kept the bytes it was read from is written from them and does not recurse.
- A tree with many nodes at the depth where a thread's stack runs low (between 800 and 850 levels of a tree on a 1.5 MB thread) still starts a thread for each node at that depth; the nodes below it are read on that thread until its stack runs low too.
- An input far deeper than a transaction can carry may reach the process's or container's thread limit, because the work starts a new thread each time the stack runs low (about one for every 1,200 levels of a chain: 4 for a chain of 5,460 levels). `Thread.Start` then throws `OutOfMemoryException`, which the codec does not wrap, so the caller sees it as it is. To refuse such input with a `CborDecodeException`, set `CborSerializer.MaxDepth` and read through `CborSerializer.Deserialize` or `Transaction.Read(bytes, era)`.
- Reporting a malformed value needs a fixed amount of stack at any depth. That was measured on x64 Linux with .NET 11 only; the codec tests check it wherever they run.

To read untrusted data of unknown depth with the least cost, decode it as `PlutusData` or place the recursion behind a list or option.

## CBOR compatibility

- A lazy union's hinted wrap does not count items in an indefinite list case. An extra item in an indefinite era block read through the facade can go unnoticed; reading the case directly with its `Read` method refuses the extra item.
- A `CborMap<TKey, TValue>`, a dictionary member and a `List<KeyValuePair<TKey, TValue>>` member read a map that repeats a key without an error, but the ledger's own map decoder (`decodeMap` in `Cardano.Ledger.Binary.Decoding.Decoder` of cardano-ledger-binary) fails on a repeated key from protocol version 9, the first of Conway, and accepts it in versions 2 to 8. Of two equal keys a decoded `CborMap<TKey, TValue>` holds the first key with the last value, and writes the bytes it read, repeated pairs included. A `Dictionary`, `IDictionary` or `IReadOnlyDictionary` member of a type of your own keeps the first key with the first value; one of a type under the namespace `Chrysalis.Codec.Types.Cardano.Core` keeps the first key with the last value; a `List<KeyValuePair<TKey, TValue>>` member keeps every pair.
- A member of your own type declared `HashSet<T>` holds one of two equal items it reads, and a value made with such a member writes its items in the set's own order. Declare the member as `List<T>` or `T[]` to keep every item in its place.
- A `[CborList]` record without `[CborTag]` that is an item of a `List<T>` or `CborList<T>`, the value of a `CborOption<T>`, or a key or value of a map inside a Plutus data type (`[PlutusData]` or `[CborConstr]`) still reads a constructor there as the plain list, and so does a `List<T>` or `[CborList]` member of such a record. Held directly as a member of the Plutus data type, either one refuses the constructor. A one-member type without a shape attribute, such as `[CborSerializable] public partial record Prices(List<long> Items) : CborRecord`, still reads a constructor as the plain list even as a direct member of a Plutus data type, and one that holds a `byte[]` takes a byte string under a tag.
- An integer member (`int`, `long`, `ulong` or another integer type) of a Plutus data type refuses a value written as a tagged bignum (tag 2 or 3, such as `C2 41 05` for 5) even when it fits, though the ledger reads it as that integer. Type it `PlutusBigInt` to read such data.

## A peer that stops answering

- A peer that answers keep-alives but not `ChainSync` or `BlockFetch` holds a `PeerClient`'s calls on those two handlers, and its `Follow`, until their token is cancelled: only the handshake and keep-alive replies have a time limit. Pass a token with a time limit longer than a wait for the next block at the chain's tip, and when it fires dispose the client and connect again. For `Follow`, call `CancelAfter` again after each event: its token covers the whole stream.

## Providers

- Reading the UTxOs of an address through `Koios`, or through `Blockfrost` when an output holds a native script, can take seconds when a stranger has left an output there whose script or datum nests thousands of lists deep, and each such output adds to the time; once the answer has arrived, neither your token nor the timeout stops it. Read addresses that strangers can pay to through `Kupmios`, `Ouroboros` or `UtxoRpc`.

## Member and case shapes the generator does not take

- A member of your own type declared `T[]` whose item is itself a `List<T>` or an array other than `byte[]` (such as `ulong[][]`) ends as a compiler error in the generated file, because the reader calls `Read` on the item's type, and a list or an array has no such method.
- A union of your own refuses, with a decode error, the null (`F6`) that a case writes when two cases share one `[CborIndex]` and are told apart by that member, or when the case is a one-member type without a tag. Make such a one-member case a list case.
- A one-member type without a shape attribute whose member is declared `T[]` (other than `byte[]`), `HashSet<T>`, `IEnumerable<T>` or `ICollection<T>` cannot be told from the other cases of a union: the build warns with CHCB001 and the union's `Read` throws. Declare the member as `List<T>`, or give the type a `[CborTag]`.
- A type declared inside another type ends as a compiler error in the generated file, because the generated code declares a top-level type of the same name in place of the nested one. Declare the type at namespace level.
- A type named like the first part of its namespace (a type `Vesting` in `namespace Vesting` or in `namespace Vesting.Contracts`) ends as a compiler error in the generated file, because the generated code names the type through its namespace, where that first name then means the type. Rename the type or the namespace.

## Building inputs by hand

- `InputBuilder`'s `PlutusScript`, and its `PlutusScriptRef` given a datum, put that datum in the witness set whatever the UTxO holds: for a UTxO that holds an inline datum, the node refuses the transaction for a datum that nothing asks for, unless an output of the transaction, or of a reference input, names that datum's hash. For such a UTxO, use `PlutusScriptInlineDatum`, or `PlutusScriptRef` with no datum. `TxBuilder` refuses the case: spend the UTxO with `AddInput(utxo, redeemer)`, and add a datum that an output names by its hash with `ProvideDatum`.

## A network past the Dijkstra fork

From protocol version 12 the node reads a transaction in Conway's form, the one the builders write unless `SetEra(Era.Dijkstra)` chooses the Dijkstra form, by the Dijkstra rules. Some of what a user still meets there:

- `AddRegisterStake(credential)` and `AddDeregisterStake(credential)`, the latter also with a script, write the stake certificates that state no deposit, which the node refuses: `TxBuilder` refuses them from version 12 with `TransactionRule.CertificateWithoutDeposit`, and `TransactionBuilder.Build` in the Dijkstra form. Give `AddRegisterStake(credential, deposit)` or `AddCertificate(RegCert.Create(credential, deposit), script, redeemer)`, and `AddDeregisterStake(credential, deposit)`, also with a script, instead: the parameters' `KeyDeposit` to register, the deposit the registration paid to deregister.
- A script that the transaction carries in its witness set and also places in one of its own outputs as a reference script, as `AddMint(policy, assets, script, redeemer)` with `DeployScript(script, address)` does, is refused as extraneous: the node counts the output's copy as given. `TxBuilder` refuses it from version 12 with `TransactionRule.ScriptAlsoInOutput`, and `TransactionBuilder.Build` in the Dijkstra form. Deploy the script in a transaction of its own, then use it by reference.
- The built-in evaluator runs no Plutus V4 script: give its units through `UseEvaluator` or `SetRedeemers`. A V4 script in the witness set needs the Dijkstra form, as Conway's form has no place for it.
- `Ouroboros.SubmitTransactionAsync` refuses a transaction in the Dijkstra form with `ArgumentException`. `MissingSigners` refuses one with sub-transactions or a script guard, and `FeeEngine.MinFee` one with sub-transactions.
