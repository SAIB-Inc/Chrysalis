# Transaction builder surface: members removed, and a stricter template

## What changed

- `OutputConfig<T>` has two parameters, `(OutputOptions options, T parameter)`. The `fee` parameter was always 0. A lambda `(options, _, _) => ...` given to `TransactionTemplateBuilder.AddOutput` becomes `(options, _) => ...`.
- `TransactionBuilder.Certificates` is gone. Read `CertificatesList`, the same certificates as an `IReadOnlyList<Certificate>?`.
- The six `TransactionBuilder.AddOutput` overloads that took an address and a value are gone. Each ended in `bool isChange = false`. Build the output with `OutputBuilder` and pass it to `AddOutput(OutputBuilder)`:
  - `AddOutput(string bech32Address, OutputValue amount, bool isChange)` becomes `AddOutput(new OutputBuilder(bech32Address, amount))`.
  - `AddOutput(byte[] addressBytes, OutputValue amount, bool isChange)` becomes `AddOutput(new OutputBuilder(addressBytes, amount))`.
  - `AddOutput<T>(string bech32Address, OutputValue amount, T datum, bool isChange)` becomes `AddOutput(new OutputBuilder(bech32Address, amount).WithInlineDatum(datum))`.
  - `AddOutput<T>(byte[] addressBytes, OutputValue amount, T datum, bool isChange)` becomes `AddOutput(new OutputBuilder(addressBytes, amount).WithInlineDatum(datum))`.
  - `AddOutput<T>(string bech32Address, OutputValue amount, T datum, Script scriptRef, bool isChange)` becomes `AddOutput(new OutputBuilder(bech32Address, amount).WithInlineDatum(datum).WithScriptRef(scriptRef))`.
  - `AddOutput<T>(byte[] addressBytes, OutputValue amount, T datum, Script scriptRef, bool isChange)` becomes `AddOutput(new OutputBuilder(addressBytes, amount).WithInlineDatum(datum).WithScriptRef(scriptRef))`.
- `AddOutput(OutputBuilder output, bool isChange = false)` is `AddOutput(OutputBuilder output)`. For `isChange: true`, call `AsChange()` on the builder: `AddOutput(new OutputBuilder(address, amount).AsChange())`. A call that passed no second argument compiles as before. `AddOutput(TransactionOutput output, bool isChange = false)` stays.
- The two `InputBuilder.PlutusScriptRef` overloads that took the script hash as `string` are gone: `(string scriptHash, PlutusData redeemer, PlutusData? datum = null, params string[] requiredSigners)` and `(string scriptHash, ICborType redeemer, PlutusData? datum = null, params string[] requiredSigners)`. Use the `ScriptHash` forms and give the signers as `KeyHash`: `PlutusScriptRef(ScriptHash.Parse(text), redeemer, datum, KeyHash.Parse(signer))`.
- In a transaction template, a redeemer whose data does not decode as Plutus data now throws `CborDecodeException` instead of being dropped, so the build no longer yields a transaction without that redeemer.
- A template whose protocol parameters have no `AdaPerUTxOByte` throws `InvalidDataException` ("Missing protocol parameter AdaPerUTxOByte.") when it builds an output. Before, it sized the output's minimum ADA with the number 4310.

## Unchanged

- A call moved to the forms above builds the same output: each removed `AddOutput` overload passed the same `OutputBuilder` on with the same `isChange`.
