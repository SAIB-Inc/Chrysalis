# Blueprint JSON is read strictly, and clashing names are reported

- The doc comment of the generated `CompiledCode` constant now reads "CBOR-encoded flat script, as CIP-57 gives it"; it read "Hex-encoded compiled UPLC flat bytes". Text only: the constant is unchanged.
- A blueprint whose JSON the reader now refuses (text after the root value, an unknown escape, a `\u` escape without four hex digits, nesting past the reader's depth limit) gets a `BLUEPRINT001` warning at its file that names the fault; before, it was read. The escapes `\b` and `\f` are decoded.
- Two blueprints in one project whose namespaces are equal, or equal ignoring case, now get one warning `BLUEPRINT005` that names both files, and neither generates; before, the compiler reported CS8785 and the generator's output for the project was lost. Give one of them another title. Two constructors of one union whose names differ only by case (`Foo` and `FOO`) now get distinct names; before, the generated code did not compile.
- A definition that emits no type (a list, an option, a primitive or a map) no longer takes part in type-name collisions, so `crashr/types/Payout` beside `List$crashr/types/Payout` is `Payout` where it was `CrashrTypesPayout`; code that named such a record by its long name uses the short one.
- Unchanged: every other generated type, member and byte; no public member changes.
