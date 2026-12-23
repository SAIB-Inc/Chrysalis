# Serialization members removed

## Removed
| Member | Use instead |
|---|---|
| `CborError.ShouldWrapReader(error, data, remainingLength, itemStart, sliced, typePath, expected)` | `CborError.ShouldWrapReader(error, itemStart, typePath)`; generated readers call it, so rebuild to regenerate |
| `CborError.BeginReadTrial`, `TakeReadTrial`, `EndReadTrial`, `FinishReadTrial`, the type `CborReadTrial` | nothing: generated code did not call them |
| `ReadHandler<T>` | `Func<ReadOnlyMemory<byte>, T>` |
| `GenericSerializationUtil.ReadPrimitive<T>(data)`, `ReadPrimitive(type, data)`, `ReadPrimitiveWithConsumed<T>` | `Read<T>`, `Read(data, type)`, `ReadAnyWithConsumed<T>`; they read any registered type, where `ReadPrimitive` refused a type that is not a primitive |
| `GenericSerializationUtil.ReadNonPrimitive<T>(data)`, `ReadNonPrimitive(type, data)` | `Read<T>`, `Read(data, type)` |
| `GenericSerializationUtil.WritePrimitive<T>`, `WriteNonPrimitive<T>` | `Write<T>` |
| `GenericSerializationUtil.IsPrimitiveType` | nothing public; check the type yourself |
| `ICborConverter`, `CborOptions` | nothing: no code used them |
| `ICborList<T>` | `CborList<T>` implements `ICborType` and `IEnumerable<T>`; `foreach` over it is unchanged |
| `CborListEnumerable<T>` | internal; `CborList<T>.GetEnumerator()` is unchanged |
| `CborConstrAttribute.IsAnyIndexAllowed` | `ConstructorIndex == -1` |
| `CborPropertyAttribute.StringKey`, `IsIntKey` | `Key`, `IntKey is not null` |

## What you may notice
- `CborError.Wrap` no longer looks inside a `TargetInvocationException`: it treats one like any other exception that is not a CBOR failure. Call it with the inner exception.
- The writers that `CborCodecCache` holds for a string, a byte array and a `CborAny` no longer check their value for null themselves; `GenericSerializationUtil.Write<T>` still refuses a null one with `ArgumentNullException`.
