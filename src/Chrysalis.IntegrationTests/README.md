# Integration tests

These xUnit v3 tests (Microsoft Testing Platform, net11.0) compare Chrysalis with a real `cardano-node` and `cardano-cli`. Every test has `Category=Integration`. Configuration comes from environment variables only; a test whose variables are missing is reported as skipped, with their names.

## What runs with nothing set up

The classes marked `Needs=Nothing` check the harness and the committed goldens and need no node. `scripts/test.sh`, which CI runs, runs them with the other test projects. Every other test here is skipped until its variables are set.

## Running against a node

`scripts/integration/run.sh` runs every `Category=Integration` test. `run.sh --funded` runs only `FundedIntegrationTests` and sets `CHRYSALIS_IT_FUNDED=1` for that run; `--devnet` sets it too, and a plain run clears it. Extra arguments go to `dotnet test`. A wallet path alone never allows spending.

## Variables

- `CHRYSALIS_NODE_SOCKET`: the node's Unix socket, used by both the SDK and the CLI.
- `CHRYSALIS_NETWORK_MAGIC`: the network magic (Preprod is `1`).
- `CHRYSALIS_NODE_VERSION`: the running node's version, recorded with the CLI output.
- `CHRYSALIS_CARDANO_CLI`: the `cardano-cli` used as the oracle. Its version is pinned per node (10.13.1.0 for node 11.1.3, 11.7.0.0 for node 11.2.1); another one fails until `Golden/SOURCES.json` lists it.
- `CHRYSALIS_CARDANO_CLI_BINARY`: the real binary to hash when `CHRYSALIS_CARDANO_CLI` is a wrapper.
- `CHRYSALIS_INTEGRATION_OUTPUT`: the folder for CLI output, records and receipts; keep it outside the tracked tree or use the ignored `.integration-artifacts/`.
- `CHRYSALIS_N2N_HOST`, `CHRYSALIS_N2N_PORT`: a loopback address (or `localhost`) and port that reach the same node as the socket; any other host is skipped.
- `CHRYSALIS_N2C_VERSION`: forces the N2C version offered, 16 to 23 (not the wire number).
- `CHRYSALIS_QUERY_ADDRESS`: a public address that holds at least one UTxO, for the UTxO queries.
- `CHRYSALIS_OGMIOS_URL`, `CHRYSALIS_KUPO_URL`: the HTTP endpoints of Ogmios and Kupo.
- `CHRYSALIS_BLOCKFROST_KEY_FILE`: the path of a Blockfrost key file, for the Preprod parameters comparison; only the test process reads it.
- `CHRYSALIS_BLOCKFROST_URL`: the API address, with no key in it, of the Blockfrost-compatible Preprod server that the key is for; blockfrost.io's own, `https://cardano-preprod.blockfrost.io/api/v0/`, closes on 30 December 2026.
- `CHRYSALIS_IT_FUNDED=1`, `CHRYSALIS_WALLET_KEY_FILE`, `CHRYSALIS_IT_COLLATERAL_TXIN` (`txid#index`), optionally `CHRYSALIS_WALLET_ADDRESS`: the tests that submit a transaction. Set the opt-in for that run only.
- `CHRYSALIS_PUBLIC_RELAY`: a public relay's host name for `NewestBlocksOfAPublicNetworkDecode`, with the port, magic and output folder above; `.github/workflows/testnet-sync.yml` runs it weekly.
- `CHRYSALIS_LEIOS_RELAY`: a relay's host name on a public Leios network (MusashiNet, magic `164`) for `ACertifiedBlockOfAPublicNetworkComesWithItsTransactions`, with the port, magic and output folder above; it keeps the block it compares as `certified-block.cbor`.
- `CHRYSALIS_DIJKSTRA_PROBES=1`: enables the two DijkstraNet tests, which require magic `6`; a node of 11.2.x with experimental protocols switched on refuses `NodeToNodeSyncKeepsEveryBlockAcrossTheFork`, since the offer holds version 16.

Never put a key value in a command, an environment variable, a log or an output file.

## Devnet

On any x64 Linux with `bash`, `curl`, `jq`, `tar`, `unzip` and the .NET SDK of `global.json`, two commands from the repository root start a throwaway devnet and run its tests:

```sh
bash test/devnet/fetch-tools.sh "$HOME/devnet-tools"
bash test/devnet/devnet.sh "$HOME/devnet-tools" "$(mktemp -d /dev/shm/devnet.XXXXXX)" "$HOME/devnet-results" -- bash scripts/integration/run.sh --devnet -c Release
```

The first fetches the tools that `test/devnet/tools.json` pins by SHA-256. The second starts a fresh chain (magic 42) from `test/devnet/shelley-spec.json`, sets the node, wallet, Ogmios and Kupo variables for its command, runs it and stops everything; the folder under `/dev/shm` keeps the keys and the node's database in RAM. `CHRYSALIS_DEVNET_VARIANT` is `default` (protocol version 10) or `pv11`; `CHRYSALIS_DEVNET_PART` narrows the run to a test-name fragment. `--devnet` leaves out `DijkstraIntegrationTests` and the Blockfrost comparison. Results are copied out only when the scan of them for the devnet's keys and addresses passes. `.github/workflows/devnet.yml` runs both variants on every pull request and fails when a test is skipped.

## Goldens

`Golden/SOURCES.json` pins the `cardano-cli` source of each version (repository, tag, licence), and its LICENSE and NOTICE are kept under `Golden/`. Live expected values come from that CLI running against the same node, never from the SDK; `golden-oracles.jsonl` records each output's SHA-256, the CLI arguments and the binary's identity. Offline fixtures are those of `Chrysalis.Network.Tests/Fixtures/Preprod`, and `Golden/Dijkstra` holds a DijkstraNet capture with its own README.
