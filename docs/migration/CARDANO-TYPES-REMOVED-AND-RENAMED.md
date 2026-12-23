# Cardano types removed and renamed

## Removed
| Member | Use instead |
|---|---|
| `CborAny.FromRaw(raw)` | `new CborAny(raw)` |
| `CborAny.FromPrimitive(write)` | nothing: no code used it; encode the value and call `new CborAny(bytes)` |
| `CborBoundedBytes` | `ReadOnlyMemory<byte>` |
| `PosixTime` | `long` |
| `VoterChoices` | `GovActionIdVotingProcedure`, which has the same shape |
| the union `TokenBundle` | `TokenBundleOutput` or `TokenBundleMint`; both stay |
| the union `MetadatumInt` | `MetadatumIntLong` or `MetadatumIntUlong`; `TransactionMetadatum` holds both and stays |

## Renamed and changed
| Member | Now |
|---|---|
| `Lovelace.FromAmount(amount)` | `Lovelace.Create(amount)`, which it only repeated |
| `ProtocolVersion.SequenceNumber` | `ProtocolVersion.Minor`; `OperationalCert.SequenceNumber` keeps its name |
| `TreasuryWithdrawalsAction.Withdrawals` | `CborMap<RewardAccount, ulong>`, was `Dictionary<RewardAccount, ulong>`; `TreasuryWithdrawalsAction.Create` takes the map, and `CborMap<RewardAccount, ulong>.Create(entries)` or `[]` builds one |
| `MetadatumBytes.Value` | `ReadOnlyMemory<byte>`, was `byte[]`; use `.Span` or `.ToArray()` where an array or span is needed |

## What you may notice
- `RewardAccount`, `MemberTermLimits`, `VotingProcedures`, `GovActionIdVotingProcedure`, `CostMdls`, `ProposedProtocolParameterUpdates`, `CborRationalNumber`, `PlutusAddress`, `Cip68<T>`, `OutputReference` and `TransactionId` now derive from `CborRecord`. `Raw`, `ConstrIndex` and `IsIndefinite` come from that base class, so code that reads them does not change, but an assembly built against the old version must be rebuilt.
