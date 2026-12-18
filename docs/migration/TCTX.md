# TCTX: scripts run under the protocol's budget; trailing script bytes

## Changed
- `TxBuilder`, templates and `TransactionBuilder.Evaluate` run every script with the protocol's maximum execution units for a transaction (`maxTxExUnits`) as its budget, as the ledger's estimator does. A script that needs more, or never ends, stops the build: `InvalidOperationException` "Script evaluation failed: …" whose inner exception is `BudgetExceededException`. Before, such a build did not return.
- When the transaction has a redeemer and the protocol parameters name no maximum (or the builder has no parameters), built-in evaluation is refused: `InvalidOperationException` "The protocol parameters name no maximum execution units; a script is not run without them." Set `ProtocolParams`, or call `ScriptContextBuilder.EvaluateTx` yourself without a budget to measure. A maximum above 9223372036854775807 is refused the same way.
- A Plutus V3 script with bytes after its program is refused when it is evaluated: `TransactionRuleException` with `Rule == TransactionRule.ScriptTrailingBytes`. The node refuses such a transaction. Before, the bytes were ignored.

## Added
- `ScriptContextBuilder.EvaluateTx(…, ExBudget? budget = null)`: the budget each script is run with. Left out, scripts are measured without a limit, as before. `ExBudget.Unlimited` is a budget like any other. Rebuild compiled callers of `EvaluateTx`: the method has one more parameter.

## Unchanged
- A build that stays under the maximum: the same units and the same bytes. Plutus V1 and V2 scripts with trailing bytes still run, as on the node. Your own evaluator (`UseEvaluator`) is not given a budget.
- The total of all redeemers' units is not compared with the maximum (the node does that).
