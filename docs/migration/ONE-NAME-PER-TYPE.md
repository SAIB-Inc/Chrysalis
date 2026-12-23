# One name per type: UplcData, AddressBytes, PlutusAddress, PlutusCredential, AcquirePoint, SnapshotPoint

## Summary

Types that shared a simple name with another type take names of their own, so that no caller needs a `using X = ...;` alias to tell them apart. Files are renamed with their types. The generated `Create` factory of every union case no longer takes the case's index, `UplcData` reads and writes its own CBOR, and `Evaluator.EvaluateScript` returns the units it measured. No encoded or decoded byte changes.

## Renamed types

| Old | New | File |
|---|---|---|
| `Chrysalis.Plutus.Types.PlutusData` | `UplcData` | `Types/PlutusData.cs` becomes `Types/UplcData.cs` |
| `PlutusDataConstr`, `PlutusDataMap`, `PlutusDataList`, `PlutusDataInteger`, `PlutusDataByteString` | `UplcDataConstr`, `UplcDataMap`, `UplcDataList`, `UplcDataInteger`, `UplcDataByteString` | in `Types/UplcData.cs` |
| `Chrysalis.Plutus.Types.Version` | `ProgramVersion` | `Types/Program.cs` (stays) |
| `Chrysalis.Codec.Types.Cardano.Core.Common.Address` (record struct) | `AddressBytes` | `Common/Address.cs` becomes `Common/AddressBytes.cs` |
| `Chrysalis.Codec.Types.Plutus.Address.Address` (record) | `PlutusAddress` | `Plutus/Address/Address.cs` becomes `Plutus/Address/PlutusAddress.cs` |
| `Chrysalis.Codec.Types.Plutus.Address.Credential` (union) | `PlutusCredential` | `Plutus/Address/Credential.cs` becomes `Plutus/Address/PlutusCredential.cs` |
| its case `VerificationKey` | `VerificationKeyCredential` | same file |
| its case `Script` | `ScriptCredential` | same file |
| `Chrysalis.Network.Cbor.LocalStateQuery.Messages.SpecificPoint` (the Acquire message record) | `AcquirePoint` | `Acquire.cs` (stays) |
| `Chrysalis.Tx.Models.ChainPoint` | `SnapshotPoint` | `ProviderInputs.cs` (stays) |

A property named `Address`, such as `TransactionOutput.Address`, keeps its name and now has the type `AddressBytes`.

## Names that stay

- `Chrysalis.Wallet.Models.Addresses.Address`, the wallet's address class.
- `Chrysalis.Codec.Types.Cardano.Core.Transaction.Credential` and every other `Script` or `VerificationKey` type.
- `Chrysalis.Network.Cbor.Common.SpecificPoint`, `AcquireTypes.SpecificPoint`, `ReAcquireIdxs.SpecificPoint` and the record `ReAcquireSpecificPoint`.
- `Chrysalis.Network.Cbor.ChainSync.ChainPoint`.
- The namespace `Chrysalis.Codec.Types.Plutus.Address`, `ConstantType.PlutusData` and the Codec union `Common.PlutusData`.
- `N2NBlockHeader.Create(int eraTag, ...)`: the struct has no `[CborIndex]`, its first member is an era tag, not a case index.

## Members that change

| Member | Now |
|---|---|
| `CborReader.DecodePlutusData(bytes)` | `UplcData.FromCbor(ReadOnlyMemory<byte>)`; `CborReader` is internal |
| `CborWriter.EncodePlutusData(data)` | `data.ToCbor()`; `CborWriter` is internal |
| `CborWriter.EncodePlutusDataDefinite(data)` | removed, with the `IsDefinite` parameter of `UplcDataList` and of `UplcDataConstr` |
| `Evaluator.EvaluateScript` (both overloads) | returns `ExUnitsResult`; before, an `EvaluationResult` whose `RedeemerTag` and `Index` were 0 |
| `Create(int tag, ...)` of a Codec union case, `Create(int idx, ...)` of a Network message | `Create(...)`: the case writes its own index |

Aliases that only gave one of these types another name go: import the namespace and use the new name (`using Chrysalis.Codec.Types.Plutus.Address;` for `PlutusAddress` and `PlutusCredential`).

## Factories that lose their index argument

The count is the number of `[CborIndex]` cases of each file; one case, one factory.

Codec, 58 in 9 files, under `src/Chrysalis.Codec/Types/Cardano/Core/`:

| File | Factories |
|---|---|
| `Certificates/Certificate.cs` | 20 |
| `Byron/ByronSsc.cs` | 8 |
| `Governance/GovAction.cs` | 7 |
| `Scripts/NativeScript.cs` | 7 |
| `Scripts/Script.cs` | 5 |
| `Governance/DRep.cs` | 4 |
| `Certificates/Relay.cs` | 3 |
| `Common/DatumOption.cs` | 2 |
| `Protocol/Nonce.cs` | 2 |

Network, 57 in 17 files, under `src/Chrysalis.Network/Cbor/`:

| File | Factories |
|---|---|
| `LocalTxMonitor/LocalTxMonitorMessage.cs` | 12 |
| `ChainSync/ChainSyncMessage.cs` | 8 |
| `BlockFetch/BlockFetchMessage.cs` | 6 |
| `Handshake/HandshakeMessage.cs` | 6 |
| `LocalTxSubmit/LocalTxSubmissionMessage.cs` | 4 |
| `Handshake/RefuseReason.cs` | 3 |
| `KeepAlive/KeepAliveMessage.cs` | 3 |
| `LocalStateQuery/Messages/Acquire.cs` | 3 |
| `LocalStateQuery/Messages/ReAcquire.cs` | 3 |
| `LocalStateQuery/QueryResponses.cs` | 2 |
| `LocalStateQuery/Messages/Acquired.cs`, `Failure.cs`, `IsMessageDone.cs`, `Query.cs`, `Release.cs`, `Result.cs` | 1 each |
| `ChainSync/N2NBlockHeader.cs` | 1 (`N2NMessageRollForward` only) |

The constructors still take the index, and a wrong one is refused when the value is written; `Create` cannot be given one.

## Before / after

| Before | After |
|---|---|
| `new PlutusDataByteString(bytes)` | `new UplcDataByteString(bytes)` |
| `PlutusData d = CborReader.DecodePlutusData(bytes)` | `UplcData d = UplcData.FromCbor(bytes)` |
| `byte[] cbor = CborWriter.EncodePlutusData(d)` | `byte[] cbor = d.ToCbor()` |
| `new PlutusDataList(values, IsDefinite: true)` | `new UplcDataList(values)` |
| `Evaluator.EvaluateScript(script, args).ExUnits.Mem` | `Evaluator.EvaluateScript(script, args).Mem` |
| `Types.Version v`, or `using Version = Chrysalis.Plutus.Types.Version;` (to avoid `System.Version`) | `ProgramVersion v` |
| `StakeDelegation.Create(2, delegator, pool)` | `StakeDelegation.Create(delegator, pool)` |
| `PlutusV1Script.Create(v1.Tag, appliedCbor)` | `PlutusV1Script.Create(appliedCbor)` |
| `Address.Create(bytes)` (Codec `Common.Address`) | `AddressBytes.Create(bytes)` |
| `using PlutusAddress = Chrysalis.Codec.Types.Plutus.Address.Address;` | `using Chrysalis.Codec.Types.Plutus.Address;` and `PlutusAddress` |
| `credential is VerificationKey vk` (Plutus union case) | `credential is VerificationKeyCredential vk` |
| `credential is Script s` (Plutus union case) | `credential is ScriptCredential s` |
| `acquire is SpecificPoint sp` (Acquire message) | `acquire is AcquirePoint ap` |
| `new Chrysalis.Tx.Models.ChainPoint(slot, hash)` | `new SnapshotPoint(slot, hash)` |

## Behaviour changes

- A text that prints a type name prints the new one: an error for a malformed address byte string names the field path `Chrysalis.Codec.Types.Cardano.Core.Common.AddressBytes.Value`; an error that names a data value prints `UplcDataConstr` where it printed `PlutusDataConstr`, and likewise for the other four records; `typeof(AddressBytes).FullName` and the other full names that reflection gives change with the types. A string in your code or in a stored snapshot that holds an old full name must follow.
- No encoded or decoded byte changes: the CBOR and Flat codecs, the builtins and the evaluator read and write the same values.
- `UplcDataList` and `UplcDataConstr` have no `IsDefinite` member; `UplcData.ToCbor()` writes the form the node writes.
- Older notes under `docs/migration/` may name the old types; the tables above give the new names.
