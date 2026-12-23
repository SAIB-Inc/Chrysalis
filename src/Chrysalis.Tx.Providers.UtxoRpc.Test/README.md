# UTxO RPC tests

Offline: `dotnet test -- --filter 'Category!=Integration'`. Every golden has its SHA-256
and a provenance line (repository, tag, commit, licence) in `Golden/manifest.tsv`; a
missing or changed file fails.

## Live

The live tests are opt-in, tagged `Category=Integration` and serialized in the `Live`
collection. Without the variables a test needs, it is skipped. Only Preprod is allowed.
Never put a key value on the command line or in a log.

| Variable | Value |
|---|---|
| `CHRYSALIS_UTXORPC_ENDPOINT` | `http://127.0.0.1:50061` (no built-in default) |
| `CHRYSALIS_UTXORPC_NETWORK` | `Preprod` |
| `CHRYSALIS_UTXORPC_HEADERS` | Optional `name=value;name=value`; split at the first `=` |
| `CHRYSALIS_TEST_WALLET_ADDRESS` | Public address, or comma-separated addresses for parity |
| `CHRYSALIS_TEST_BLOCKFROST_KEY_FILE` | `<path>`; read only inside the test process |
| `CHRYSALIS_TEST_WALLET_KEY_FILE` | `<path>`; read only inside the funded test process |
| `CHRYSALIS_TEST_FEE_LEDGER_FILE` | Ledger path; required with the wallet key file |
| `CHRYSALIS_TEST_FEE_BUDGET_LOVELACE` | The fee budget the ledger enforces, for example `5000000` |
| `CHRYSALIS_UTXORPC_RECORD_DIR` | Recorder destination; leave unset otherwise |
| `CHRYSALIS_UTXORPC_RECORD_ADDRESS` | Public third-party address; never the wallet |
| `CHRYSALIS_UTXORPC_RECORD_TX` | Recent public transaction with metadata |
| `CHRYSALIS_UTXORPC_RECORD_HASH_REFS` | Optional comma-separated `hash#index` references for the recorder |

Reads and Blockfrost parity, without spending: leave the wallet key file and every
`CHRYSALIS_UTXORPC_RECORD_*` variable unset and run
`dotnet test -- --filter 'Category=Integration'`. Add the manifest's recorded address to
the address list to check a fresh recording against Blockfrost.

The funded transfer: set the wallet key file, the fee ledger and the fee budget, then run
`dotnet test -- --filter 'FullyQualifiedName~FundedTransferTests'`. Only an ADA-only input
is used, every output pays the wallet and the fee must not exceed 1 ADA. The ledger
reserves the fee before submission and never gives it back; nothing is resubmitted.
Waiting for confirmation is bounded by ten minutes, then the read-back by one minute.

Dolos 1.6.3's four parameter gaps are named once in `DolosGaps`; recorded tests assert
those exact values and parity excludes only the affected parts.

To recapture the Blockfrost reference-script hash, set the network, the Blockfrost key
file and the record directory, then run
`dotnet test -- --filter 'FullyQualifiedName~Recorder.RecordsReferenceScriptHash'`. It
stores only the endpoint, the UTC date and the hash. Update the manifest's date and
SHA-256, then rebuild and run the recorded tests.
