# Known issues

## Very deep Plutus data types

A Plutus data type you define that contains itself directly (a blueprint tree such as `Leaf | Node(Tree, Tree)`, a linked chain, or a record with a field of its own type) is now read and written at any nesting depth, and a malformed value that deep raises a decode error instead of ending the process: when the stack runs low, the work continues on another thread (see `docs/migration/X47.md` and `docs/migration/X47-C.md`). What remains:

- C#'s own record equality, `GetHashCode` and `ToString` on a very deep value take one call level per nesting level, and the generator does not own those members. Compare, hash or print only values of a depth you know, or compare their encoded bytes.
- A type that reaches itself only through another type (`A` holds `B`, `B` holds `A`) is not recognised: it is read and written one call level per nesting level, as before.
- A union with a hand-written reader keeps that reader's own limit, and its generated writer keeps one call level per level for a value built in code.
- A type that nests through `CborList<T>` or `CborOption<T>` is read lazily, but a deep value of it built in code is still written one call level per nesting level.
- Writing a value built in code used under 288 (chain), 576 (tree) and 192 (self record) bytes a level at a maximum-size transaction's 5,460, 2,730 and 8,191 levels on a 1.5 MB thread; a write asks the same hop question as a read. A chain built in code and written at 5,460 levels took no hop on a 1.5 MB thread; a value that was read is written from its preserved bytes and does not recurse.
- A tree with many nodes at the depth where a thread's stack runs low (between 800 and 850 levels of a tree on a 1.5 MB thread) still starts a thread for each node at that depth; the nodes below it are read on that thread until its stack runs low too.
- An input far deeper than a transaction can carry may reach the process's or container's thread limit, because each hop starts a thread (about one for every 1,200 levels of a chain: 4 for a chain of 5,460 levels). `Thread.Start` then throws `OutOfMemoryException`, which the codec does not wrap, so the caller sees it as it is. To refuse such input with a `CborDecodeException`, set `CborSerializer.MaxDepth` and read through `CborSerializer.Deserialize` or `Transaction.Read(bytes, era)`.
- Reporting a malformed value needs a fixed amount of stack at any depth. That was measured on x64 Linux with .NET 11 only; rows E1 to E4 of the codec tests check it wherever the tests run.

To read untrusted data of unknown depth with the least cost, decode it as `PlutusData` or place the recursion behind a list or option.

## CBOR compatibility

- Constructor alternatives above `Int32.MaxValue` are refused.
- A lazy union's hinted wrap does not count items in an indefinite list case. An extra item in an indefinite era block read through the facade can go unnoticed; reading the case directly with its `Read` method refuses the extra item.
