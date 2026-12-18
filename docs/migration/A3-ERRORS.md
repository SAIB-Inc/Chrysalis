# A3-ERRORS: errors that state the reason

Failures now say what was wrong, by how much, and on which network. Code that matched an old text must match the new one; exception types do not change, and the one new rule is `TransactionRule.WrongNetwork`.

## Texts that changed (before, then after)

- `TxBuilder.Complete` and templates, short of funds: `Insufficient spending funds.`, then `Insufficient spending funds: short 5000000 lovelace from 3 UTxOs.` The figure is what you must still add once every UTxO the builder holds is counted, whatever the selection took; the count is the UTxOs spent plus those left. A missing token reads `short 1 token: {policy}.{asset} 2 from 1 UTxO` (the first three, asset name in hex; `{n} lovelace and ` comes first when lovelace is short too), and a builder with nothing short and no UTxO to spend reads `no UTxO available to spend`. `Insufficient collateral funds.` is unchanged.
- `CalculateFee` (low level, selects no UTxO): the same text with `from 1 input` (`from 3 inputs`) for the tail, counting the inputs it was given.
- `Fee structure did not settle.`, then `Fee structure did not settle: the needed fee went from {a} to {b} lovelace.` (`was {f} lovelace` after one round; `at the fixed fee of {f} lovelace` with a fixed fee; the plain text when no round was priced).
- `Mnemonic.Restore`: `Seed has invalid words.`, then `Seed has invalid words: word 3 is not in the word list.` The position counts from 1; the word itself is never in the message.
- `Transaction.Sign` (three overloads): `Transaction type not supported`, then `Transaction type not supported: ShelleyTransaction` (the case's type name).
- `Ouroboros.GetUtxosAsync`, bad address: `Invalid Bech32 address.`, then `Invalid Bech32 address: ` and the parser's reason.
- A script that fails during a build, wrapped as `Script evaluation failed: mint:0 (script=...)`: the message now ends with `; traces: x, y` when the script called `trace`.
- `InputOutputMapping.GetReferenceInput` returned 0 for an Id never added; it now throws `KeyNotFoundException` naming the Id, as `GetInput` does.

## Provider errors

`ProviderException.Message` now carries the server's reason for every error made with a detail: `Test Read: HTTP 403: project is over its daily request limit`, cut at 200 characters (then `...`). `Detail` keeps its 1,024 characters. The credentials the provider knows are masked in `Message` as in `Detail`; a `ProviderException` built by user code with a detail must pass it redacted. A provider text without a detail is unchanged. `ProviderHttp.MayHaveBeenAccepted` shows the reason once, before its clause: `Test Submit: HTTP 503: mempool is full; the transaction may have been accepted`.

## Traces

`EvaluationException.Traces` (new, `IReadOnlyList<string>`) holds the text of each `trace` call a failed script made. `Evaluator.EvaluateScript` fills it by running a failed script once more with its debug state on; a script that succeeds is not run twice and pays nothing. A `trace` whose own call ran the budget out is listed too.

## The network rule

`TransactionRule.WrongNetwork` is new, last in the enum. Chrysalis refuses a transaction whose body network id, Shelley-era outputs (the collateral return included), withdrawal accounts or change address name a different network from the provider's (id 1 for Mainnet; 0 for Testnet, Preview and Preprod); when the provider's network is Unknown, as on a local devnet, they must instead agree with the body's network id, or with each other when it has none. Byron addresses carry no network id and are not checked; reward accounts inside certificates and proposals are not checked. `Complete()` and templates throw `TransactionRuleException`; `TransactionValidator.Validate` has no provider, so it applies the agreement form only and reports the issue once.

A provider must report its true network (`ICardanoDataProvider.NetworkType`): an implementation that leaves it unassigned reports `Testnet`, the enum's first member, and every mainnet transaction is then refused. Kupmios, and Blockfrost or Koios given a url, default to Preview, so a mainnet user who kept that default is now refused by `WrongNetwork`: pass the network you use.

The tests that name `TransactionRule.WrongNetwork` and `EvaluationException.Traces` arrive with those members, because they cannot compile before them.
