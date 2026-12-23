# Network message records: typed fields and plain names

- `ReplyGetSizes.Sizes` changes from `List<ulong>` to the record `MempoolSizes`; a caller reads `Sizes.CapacityInBytes`, `Sizes.SizeInBytes` and `Sizes.TxCount` where it read the list's items 0, 1 and 2.
- `ReplyGetMeasures.Slot` is renamed `TxCount`, and `ReplyGetMeasures.Measures` changes from `Dictionary<string, CborList<ulong>>` to `Dictionary<string, Measures>`; a caller reads `CurrentSize` and `MaxCapacity` of each value where it read the list's items 0 and 1.
- `GetTipAsync`, on `LocalStateQuery` and on `LedgerSnapshot`, returns `LedgerTipResponse` instead of `Tip`, which has no block number; a caller reads `Point` as before, and `Tip.BlockNumber` changes from `int?` to `int`, so a chain-sync tip needs no `.Value`.
- `IsMessageDone` is renamed `Done`; a caller writes `Done` where it wrote `IsMessageDone`, and qualifies it by namespace where the same file imports the `Done` of `Chrysalis.Network.Cbor.LocalTxMonitor` or `Chrysalis.Network.Cbor.LocalTxSubmit`.
- A query whose nested wrapper is an indefinite-length array reads as a `GlobalQuery` that keeps the bytes of the whole query in `Raw`, not as a `BaseQuery` around that wrapper; a node takes no indefinite-length array for a wrapper.
- A `UtxoByTxInQuery` that holds a simple value below 32 written in two bytes (`0xF8`, then the value), which RFC 8949 does not allow, reads as a `GlobalQuery` of its selector alone; it used to read as a `UtxoByTxInQuery`.
- `N2CVersionData.Query` changes from `bool?` to `bool`; a caller passes a `bool` where it could pass `null`.
- `N2NVersionData.PeerSharing` and `N2NVersionData.Query` change from `int?` and `bool?` to `int` and `bool`; a caller passes both values where it could pass `null`, and node-to-node version data is read as an array of exactly four items.
