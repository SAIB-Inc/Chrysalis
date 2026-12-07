# Known issues

## Very deep Plutus data types

A Plutus data type you define that contains itself directly (a blueprint tree such as `Leaf | Node(Tree, Tree)`, a linked chain, or a record with a field of its own type) is now read and written at any nesting depth, and a malformed value that deep raises a decode error instead of ending the process (the error is large at that depth; see below): when the stack runs low or the thread has used 48 KB since its first such call, the work continues on another thread (see `docs/migration/X47.md`). What remains:

- C#'s own record equality, `GetHashCode` and `ToString` on a very deep value take one call level per nesting level, and the generator does not own those members. Compare, hash or print only values of a depth you know, or compare their encoded bytes.
- A type that reaches itself only through another type (`A` holds `B`, `B` holds `A`) is not recognised: it is read and written one call level per nesting level, as before.
- A union with a hand-written reader keeps that reader's own limit, and its generated writer keeps one call level per level for a value built in code.
- A type that nests through `CborList<T>` or `CborOption<T>` is read lazily, but a deep value of it built in code is still written one call level per nesting level.
- Writing a value built in code used under 288 (chain), 576 (tree) and 192 (self record) bytes a level at a maximum-size transaction's 5,460, 2,730 and 8,191 levels on a 1.5 MB thread; a write asks the same hop question as a read. A chain built in code and written at 5,460 levels hopped 28 times on a 1.5 MB thread; a value that was read is written from its preserved bytes and does not recurse.
- The error for a malformed value N levels deep carries N inner exceptions and about 17 x N x N characters of type path (about 1 GB at 5,460 levels); keep only its `Offset`, `Expected` and `Actual`, and do not log it with `ToString()`. The size of the error grows with the square of the depth; a follow-up that must ship (X47-C) makes it linear.
- A tree with many nodes more than about 30 levels down starts a thread for each of them: a valid 12 KB tree of that shape read in about 60 ms instead of under 2 ms.
- An input far deeper than a transaction can carry may reach the process's or container's thread limit, because each hop starts a thread (about one for every 40 levels of a chain). `Thread.Start` then throws `OutOfMemoryException`, which the codec does not wrap, so the caller sees it as it is.
- The 48 KB budget was measured on x64 Linux with .NET 11 only: there a malformed chain 5,460 deep was reported at 96 KB and below and ended the process at 128 KB, because reporting an error costs about 14 KB of stack a level. Where that cost is higher, a malformed value nested deeper than a thread can unwind may still end the process; row E1 of the codec tests checks it.

To read untrusted data of unknown depth with the least cost, decode it as `PlutusData` or place the recursion behind a list or option.
