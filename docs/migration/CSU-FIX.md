# CSU-FIX: RandomImprove counts a UTxO toward every asset it holds

## What changed

- `CoinSelectionUtil.Select` with `CoinSelectionStrategy.RandomImprove`, and `RandomImproveAlgorithm`, count each selected UTxO toward every requested asset. Before, a UTxO taken for one asset was not counted toward the next, so a pool that held the tokens was refused with "UTxO Balance Insufficient - missing asset: …" (one UTxO with 1 A and 1 B could not pay 1 A and 1 B).
- `TxBuilder.UseCoinSelector(CoinSelectionStrategy.RandomImprove)` now selects token inputs with that strategy. Since T4, a token request the strategy refused was retried largest-first without saying so; that retry is removed. For amounts in the ledger's range, the strategy itself now finds inputs for every token request the retry found them for; the inputs it picks, and so the fee, can differ from the largest-first pick.
- `CoinSelectionResult.AssetsChange` is unchanged whenever the selected and the requested quantities of a token each sum to at most `ulong.MaxValue`. A sum above that used to wrap and no longer does: a positive difference (selected minus requested) that fits 64 bits is returned, and a positive difference above `ulong.MaxValue` throws `OverflowException`.
