# Network message records: typed fields and plain names

- `ReplyGetSizes.Sizes` changes from `List<ulong>` to the record `MempoolSizes`; a caller reads `Sizes.CapacityInBytes`, `Sizes.SizeInBytes` and `Sizes.TxCount` where it read the list's items 0, 1 and 2.
- `ReplyGetMeasures.Slot` is renamed `TxCount`, and `ReplyGetMeasures.Measures` changes from `Dictionary<string, CborList<ulong>>` to `Dictionary<string, Measures>`; a caller reads `CurrentSize` and `MaxCapacity` of each value where it read the list's items 0 and 1.
