# Coin selection surface: private algorithms, an undefined strategy, RewardAccount.Value

## Removed or narrowed
| Member | Use instead |
|---|---|
| `CoinSelectionUtil.LargestFirstAlgorithm` (public) | private now; call `CoinSelectionUtil.Select` with `CoinSelectionStrategy.LargestFirst` |
| `CoinSelectionUtil.RandomImproveAlgorithm` (public) | private now; call `CoinSelectionUtil.Select` with `CoinSelectionStrategy.RandomImprove` |
| `RewardAccountExtensions.Value(this RewardAccount)`, the call `account.Value()` | the property `account.Value`, the same `ReadOnlyMemory<byte>` |

## What you may notice
- `CoinSelectionUtil.Select` throws `ArgumentOutOfRangeException` for a `CoinSelectionStrategy` value that is not defined, such as `(CoinSelectionStrategy)99`. Before, any undefined value selected inputs largest-first without saying so. `LargestFirst` and `RandomImprove` select as before.
- `account.Value()` on a null `RewardAccount` threw `ArgumentNullException`; `account.Value` on a null account throws `NullReferenceException`.
