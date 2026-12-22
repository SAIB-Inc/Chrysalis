# PL-1: Flat input ends at its filler, and four Plutus fixes

## What changed

- `FlatDecoder.DecodeProgram`, the calls that decode through it (the next point lists them) and `Evaluator.EvaluateScript` throw `InvalidOperationException` for Flat bytes with data after the program's filler, or with a filler that ends inside a byte, as the node does in phase 1. Before, such a script was priced, and its address could never be spent.
- `FlatDecoder.DecodeProgram`, `ScriptApplicator.ApplyParameter`, `ScriptApplicator.ApplyParameters`, the Chrysalis.Tx `Script.ApplyParameters` extensions and `FlatEncoder.EncodeProgram(FlatDecoder.DecodeProgram(..))` throw `InvalidOperationException` for a variable index above `int.MaxValue`. Before, the index was capped, so the bytes written back differed from the script given. With no parameter to apply, `ApplyParameters` returns the script as given and decodes nothing. `Evaluator.EvaluateScript` still runs such a script, as the node does.
- `verifyEcdsaSecp256k1Signature` with `r = 0` or `s = 0` gives `False`. Before, it failed the script with `EvaluationException`.
- `trace` with a message that is not a string fails the script with `EvaluationException`. Before, it returned its second argument. When the charge for `trace` alone exhausts the budget, the script stops on the budget and not on the type error the node reports.
- `ListConstant.Values` of an evaluation result is the list the script holds. Before, after `tailList`, `dropList` or `case` it was the whole array the list shares, also as an item of another list. On a list moved that way, each read of `Values` copies the visible items, so read it once. A `with { Values = x }` on a list is the list `x`.
