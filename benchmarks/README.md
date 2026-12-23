# Benchmarks

Run every command from the repository root, with the SDK that `global.json` pins.

## Chrysalis.Benchmarks

BenchmarkDotNet suites over the public API, run with BenchmarkDotNet's default job and its memory
diagnoser. The arguments after `--` go to BenchmarkDotNet; `quick` first runs the chosen suites
in-process and short, which shows that they run and is not a measurement. Needs nothing.

- `CodecBenchmarks`: decoding, re-encoding and reading the inputs of one Conway block and one transaction.
- `PlutusBenchmarks`: decoding one Plutus script from its Flat bytes, and evaluating it.
- `TransactionBenchmarks`: building a payment, balancing its fee and change, and signing it with a wallet.
- `CryptoBenchmarks`: Ed25519 signing and verifying, Blake2b-256 hashing, and Bech32 encoding and decoding.
- `NetworkBenchmarks`: decoding one chain-sync header and its point, and framing one multiplexer segment.

```
dotnet run -c Release --project benchmarks/Chrysalis.Benchmarks -- --filter '*'
dotnet run -c Release --project benchmarks/Chrysalis.Benchmarks -- quick --filter '*CodecBenchmarks*'
```

`Chrysalis.Benchmarks/fixtures/` holds one public block, one public transaction and the protocol
parameters, and `data/plutus_use_cases/` one validator from the Plutus (Apache-2.0) and plutuz (MIT)
repositories; no secrets. Licence and notice files sit beside the data, and `THIRD-PARTY-NOTICES.md`
in the repository root lists every source and commit.

## UtxoRpcBench

Decodes UTxO RPC search and parameter replies from two recorded replies embedded in the project; no
network call. The job is short, so compare the bytes allocated per call; the timings are noisy. Run it with
`dotnet run -c Release --project benchmarks/UtxoRpcBench -- --filter '*' --artifacts DIRECTORY`.

## Chain-sync comparison

`ChainSyncBench` (Chrysalis, .NET), `PallasChainSyncBench` (Rust) and `GouroborosChainSyncBench` (Go)
sync blocks from a node over N2C and N2N; `chainsync.sh` runs all three in turn, with
`src/Chrysalis.Network.Cli` for the N2N rows of Chrysalis. Needs a synced Cardano node with its Unix
socket (N2C) and TCP port (N2N), a Rust toolchain and Go 1.25.1 or later.

```
(cd benchmarks/PallasChainSyncBench && cargo build --release)
(cd benchmarks/GouroborosChainSyncBench && go build)
SOCKET=/path/to/node.socket benchmarks/chainsync.sh
```
