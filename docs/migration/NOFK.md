# NOFK: the native-script threshold is a signed 64-bit integer

## Changed (breaking)
- `ScriptNOfK.N` and `NativeScriptExtensions.N()` (gone since: see `REMOVED-UNUSED-MEMBERS.md`) return `long` (before: `int`), and `ScriptNOfK.Create(tag, n, scripts)` takes a `long` n. Passing an `int` still compiles; change `int n = script.N();` to `long`. Rebuild compiled callers.
- `ProviderValues.NativeScript` no longer throws `OverflowException`; a `required` that is not a whole signed 64-bit number is a `FormatException`.

## Fixed
- A threshold outside the 32-bit range, which the ledger allows (`n : int64`), is read. Before, reading `N` threw `CborDecodeException`.
- Blockfrost and Koios native scripts: `required` may be any signed 64-bit integer, negative ones included (the ledger treats a threshold of zero or less as always met). Before, a negative value and one above 2,147,483,647 were refused (`FormatException` or `OverflowException`) and surfaced as a `ProviderException`.

## Unchanged
- The bytes of every script, and a threshold outside the signed 64-bit range: the script still reads and re-encodes unchanged, and reading `N` throws `CborDecodeException`.
