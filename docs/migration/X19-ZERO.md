# X19-ZERO: the read path allocates nothing

## Summary

`Block` and `TransactionBody` are no longer `union` declarations. Each is a 24-byte struct marked `[Union]`
that holds the bytes of its value and the number of its case, and nothing else. A value read from a block
or a transaction is no longer boxed: `foreach` over `block.TransactionBodies` and over `body.Inputs`,
`blockWithEra.Block` and `tx.Body` allocate 0 bytes. The facade of X19 is unchanged: no member of it, and
no member of its four lists, changes its name, its type or its meaning, and the code that calls it needs no edit.
Every decoded value, every byte written and every hash is the same.

The language keeps working as before. `switch` and `is` over the two unions still list every case, and a
`switch` that misses one is still the error CS8509. The types are real C# 15 unions in the sense that
matters to a caller: the compiler reads a case through `TryGetValue` and never boxes it.

## Unchanged

- Every member of the facade and of its lists: `Slot`, `Height`, `Hash`, `Era`, `Header`, `TransactionBodies`,
  `TransactionWitnessSets`, `InvalidTransactions`, `AuxiliaryDataSet()` and the members of a body.
- `switch` and `is` over `Block` and `TransactionBody`, with the missing-case error; the conversion from a
  case type to the union; `Raw`, `Read` and `Write`.
- Where a repeated key (apart from item 5), a definite item count below the case's required members or a boundary block in a
  main-block envelope is refused, and the type of the exception (for the boundary block also its `Actual` and `TypePath`).

## New

- `foreach` over `block.TransactionBodies` and over `body.Inputs` allocates nothing. `blockWithEra.Block`
  and `tx.Body` build no index and no box.
- `HasValue` (a union that holds a case), `TryGetValue(out TCase)` for each case, and `Detach()`.
- Two public helper types, `CborViewWalk` and `CborItemCursor`, for the code the generator writes: they are not for callers.
  Nothing else is public.

## Changed

1. **A matched transaction body is a view.** `body is ConwayTransactionBody c` gives a value that holds the
   body's bytes and decodes nothing; so does every other case, a Byron body (`ByronTx`) included. Each member
   read walks from the start of the body to that member, and a member after `Outputs` walks past the outputs. To
   read many members of one body, index it once: `ConwayTransactionBody.Read(body.Raw)`, which is one walk,
   after which every member is a slice read.
2. **A matched block is indexed at the match**, as the getter indexed it before: `block is ConwayBlock c` walks
   the block once. Matching the same block twice walks it twice; keep the matched value. A union of your own
   follows one of these two rules by its cases: with a map case among them, every case, a list case included, is
   a view at the match (item 1); with list cases only it is indexed, as a block is.
3. A type test on a case type does not throw for a body. Any other pattern on the two unions (`is ICborType`,
   `is object`, a pattern on `Value`) goes through `Value`: it indexes, boxes, and refuses the two forms of item 5.
4. **`Value` builds an indexed, boxed case on each call.** It exists for `IUnion` and for reflection. Use
   `switch` or `is` on the case types instead: they allocate nothing. On the benchmark row that switches twelve
   held unions, three of them transaction bodies, the row took 26 ns before and takes about 29 ns with a
   compiled `switch`, about 1.0 ns more for each body it switches; asking each case in turn with `TryGetValue`
   calls built as an expression takes about 29 ns (advisory readings on a shared build machine; the Azure
   measure is owed).
5. **Two checks are lost** where the index walk used to make them: an indefinite-length era block with three or
   more of its members missing, read through the facade, is not refused at `blockWithEra.Block` (the members that
   are there read as before, a member that is missing is refused when it is read, and a match on the block,
   `Value` and `TryGetValue` index it and refuse it with a `CborDecodeException`, as the read at `.Block` did;
   only the case's own `Read` throws the reader's `CborException`), and a key repeated outside 0 to 63 in a
   transaction body is not refused at `tx.Body` (a case-type match succeeds; `Value` and `TCase.Read(x.Raw)` refuse
   it). Neither form is on a chain the ledger accepted. The refusals that remain are made where they were: a repeated key
   from 0 to 63, a body that is not a map, a definite item count below the case's required members, and a boundary block
   in an era-1 envelope. A definite era block with more items than its members is now refused at `blockWithEra.Block`.
6. `ToString()` of the two unions prints the case name, for example `TransactionBody(ConwayTransactionBody)`,
   and decodes nothing. Two values of these unions, or of their eleven case records, are equal when they hold the
   same case over the same slice of the same array, not when their bytes are equal: a value read from a copy
   of the bytes is not equal to one read from the original.
7. The two types are 24-byte structs marked `[Union]`, no longer `union` declarations. Storing a value keeps
   its whole source array alive: one stored `TransactionBody` holds its whole block. A value shared between
   threads is written like any multi-word struct: a write to a shared field while another thread reads it can
   tear, so publish it as you publish any struct of that size.
8. An error raised while finding a member of a matched body or block, a repeated key found while stepping
   through the bodies of a block or scanning a body for its era, or a malformed header of an input list or of a
   list of bodies met by `foreach`, carries the name of the walker (`CborViewWalk`, `CborItemCursor`) or of
   `TransactionBody` in its `TypePath`, not the case and member; the refusal of a lost block (item 5) names `Block`,
   not `BlockWithEra.Block`. Where each is raised and its exception type are as before, except as item 5 says.
   On bytes that have not changed since they were read, finding a member does not fail.
9. Read through `ICborType`, the two unions answer `ConstrIndex` -1 and `IsIndefinite` false; the matched
   case gives its own values.

## Lifetime

A decoded value is a view of the caller's `ReadOnlyMemory<byte>`. It owns nothing and copies nothing, and it is
valid while those bytes are unchanged. This was already true of every record; a union now depends on it for
everything it reads.

- If the bytes are overwritten, or the array goes back to a pool, a later read returns whatever is there: another
  value's data, or a `CborDecodeException`. Use the value before the buffer is released, or detach it.
- `Detach()` copies the value's bytes once into a new array and returns the same type over it. It ends both the
  reuse hazard and the retention of the source array.
- Bytes that come from `Chrysalis.Network` need nothing: each message is copied once into a fresh array and
  that array is never reused.

## Replaces

For these two unions, these lines of X11's "What callers see change" (`docs/migration/X11.md`): item 4 (`ConstrIndex` and
`IsIndefinite`; here item 9), item 5 (equality and `ToString`; here item 6), item 6 (`HasValue` and `TryGetValue` are gone;
here "New" and item 4), item 7 (a struct case is boxed on every access; here items 1 and 2) and the X16 row of its table (a
standard `union`, 8 B; here item 7). For the bodies of a block, X19's lines that each element allocates its box and that a
LINQ call over a list costs 24 B more (`docs/migration/X19.md`, "Walking a block"): a list now holds a 24-byte union, so that
call costs 40 B by size (not measured). The witness sets of a block and the outputs of a body still allocate the
box of each element; the bodies of a block and the inputs of a body do not.
