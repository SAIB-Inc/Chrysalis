# REDEEMER-INDEX: `Redeemer(block)` returns the redeemer of that exact input

Added `TransactionInputComparer` (namespace `Chrysalis.Codec`, with `Instance` and `Compare`), the ledger's order of a transaction's inputs (transaction id bytes, then index as a number). `InputExtensions.Redeemer` uses it and now returns the Spend redeemer of that exact input, or null.

What a caller sees:
- Two inputs of one transaction (same id, different index) each get their own redeemer; before, both got the one at the first input's position.
- An index of 10 or more is ordered as a number (10 after 9).
- Only a Spend redeemer (tag 0) answers, in the list and the map form: a Mint, Cert, Reward, Voting or Proposing redeemer with the same index no longer does, and an input with no Spend redeemer gives null.
- An input that no transaction of the block spends gives null; before, it could get a redeemer of the block's first transaction.
- An input that a body lists twice (a body before Conway may) counts once, as the ledger's set of inputs does.
