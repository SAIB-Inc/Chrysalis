# DijkstraNet

Captured on 2026-11-17 from a local cardano-node 11.2.1 synced to public
DijkstraNet, network magic 6. `manifest.json` pins every captured file by SHA-256;
`../SOURCES.json` pins that manifest. The manifest names the official Intersect
image digest, the consensus revision, the genesis files and the CLI that produced
the answers. No implementation code or private credential is included.

## Fork

The window keeps every block at heights 64737–64740, with its raw header and N2N
ChainSync message. Heights 64737–64738 are Conway; 64739–64740 are Dijkstra. The
header and block tags are those of consensus revision
`808e400545729b1246ba4393c69326ec4a04a730`.

## Conway submission

One Chrysalis-built Conway self-transfer was submitted to the node using wire era 6.
The node returned AcceptTx (`8101`); the same-node CLI then observed its two outputs
at the original address. The manifest records the public transaction id, the
2,000,000-lovelace transfer and the 168,493-lovelace fee. `utxos-before.json` and
`utxos-after.json` retain the node's results.

## Node answer to the parameters query

`parameters.node-answer.cbor` is the whole reply message `[4, result]` of a
cardano-node 11.2.1 synced to public DijkstraNet (network magic 6), to the era-7
current-parameters query `820082078103`. It was captured on 2026-12-15 (UTC), in
epoch 58, and is 3,777 bytes with SHA-256
`53223834b0afc978bbf3dd6addab73bbde221c99c4d1af461e5b3b0a47e53769`.
`DijkstraParameterQueryTests` compares it with `parameters.json`.

## Configuration attribution

The copied configuration and genesis files come from
`input-output-hk/cardano-playground` under Apache-2.0; LICENSE and NOTICE are
retained here. No matching public commit was found for the served file set, so the
pin is its 2026-11-17 fetch date plus each served file's SHA-256. The manifest and
`../SOURCES.json` distinguish copied configuration from public node outputs.
