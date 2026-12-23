# Network message records: typed fields and plain names

- `ReplyGetSizes.Sizes` changes from `List<ulong>` to the record `MempoolSizes`; a caller reads `Sizes.CapacityInBytes`, `Sizes.SizeInBytes` and `Sizes.TxCount` where it read the list's items 0, 1 and 2.
- `ReplyGetMeasures.Slot` is renamed `TxCount`, and `ReplyGetMeasures.Measures` changes from `Dictionary<string, CborList<ulong>>` to `Dictionary<string, Measures>`; a caller reads `CurrentSize` and `MaxCapacity` of each value where it read the list's items 0 and 1.
- `GetTipAsync`, on `LocalStateQuery` and on `LedgerSnapshot`, returns `LedgerTipResponse` instead of `Tip`, which has no block number; a caller reads `Point` as before, and `Tip.BlockNumber` changes from `int?` to `int`, so a chain-sync tip needs no `.Value`.
- `IsMessageDone` is renamed `Done`; a caller writes `Done` where it wrote `IsMessageDone`, and qualifies it by namespace where the same file imports the `Done` of `Chrysalis.Network.Cbor.LocalTxMonitor` or `Chrysalis.Network.Cbor.LocalTxSubmit`.
- A query whose nested wrapper is an indefinite-length array reads as a `GlobalQuery` that keeps the bytes of the whole query in `Raw`, not as a `BaseQuery` around that wrapper; a node takes no indefinite-length array for a wrapper.
