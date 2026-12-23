<div align="center">
  <h1>Chrysalis</h1>
  <p><strong>A native .NET toolkit for Cardano blockchain development</strong></p>

  <a href="https://www.nuget.org/packages/Chrysalis">
    <img src="https://img.shields.io/nuget/vpre/Chrysalis.svg?style=flat-square" alt="NuGet">
  </a>
  <a href="https://github.com/SAIB-Inc/Chrysalis/blob/main/LICENSE.md">
    <img src="https://img.shields.io/badge/License-MIT-blue.svg?style=flat-square" alt="License">
  </a>
  <a href="https://github.com/SAIB-Inc/Chrysalis/stargazers">
    <img src="https://img.shields.io/github/stars/SAIB-Inc/Chrysalis.svg?style=flat-square" alt="Stars">
  </a>
  <a href="https://dotnet.microsoft.com/download">
    <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" alt=".NET">
  </a>
  <a href="https://cardano.org/">
    <img src="https://img.shields.io/badge/Cardano-Compatible-0033AD?style=flat-square" alt="Cardano">
  </a>
</div>

<br>

CBOR serialization, transaction building, wallet management, Ouroboros mini-protocols, and a pure managed Plutus VM — everything you need to build on Cardano in .NET.

## Installation

```bash
dotnet add package Chrysalis --prerelease
```

Or install individual packages:

```bash
dotnet add package Chrysalis.Codec   --prerelease   # CBOR serialization + source generation
dotnet add package Chrysalis.Network --prerelease   # Ouroboros mini-protocols (N2C/N2N)
dotnet add package Chrysalis.Tx      --prerelease   # Transaction building + fee calculation
dotnet add package Chrysalis.Wallet  --prerelease   # Key management + address handling
dotnet add package Chrysalis.Plutus  --prerelease   # Pure managed UPLC/CEK machine
dotnet add package Chrysalis.Tx.Providers.Blockfrost --prerelease # Blockfrost provider
dotnet add package Chrysalis.Tx.Providers.Koios --prerelease # Koios provider
dotnet add package Chrysalis.Tx.Providers.Kupmios --prerelease # Kupo/Ogmios provider
dotnet add package Chrysalis.Tx.Providers.Ouroboros --prerelease # Local-node provider
dotnet add package Chrysalis.Tx.Providers.UtxoRpc --prerelease # Optional UTxO RPC provider
```

## Packages

| Package | Description |
|---|---|
| **Chrysalis** | Umbrella package: one reference for the main libraries |
| **Chrysalis.Codec** | Attribute-driven CBOR serialization with source-generated encoders/decoders |
| **Chrysalis.Network** | Ouroboros N2C/N2N mini-protocols with pipelined ChainSync + BlockFetch |
| **Chrysalis.Tx** | Transaction building, fee and collateral calculation, Plutus script evaluation |
| **Chrysalis.Tx.Providers.Blockfrost** | Blockfrost data provider for `Chrysalis.Tx` |
| **Chrysalis.Tx.Providers.Koios** | Koios data provider for `Chrysalis.Tx` |
| **Chrysalis.Tx.Providers.Kupmios** | Kupo/Ogmios data provider for `Chrysalis.Tx` |
| **Chrysalis.Tx.Providers.Ouroboros** | Local-node data provider for `Chrysalis.Tx` |
| **Chrysalis.Tx.Providers.UtxoRpc** | Optional UTxO RPC data provider for `Chrysalis.Tx` (.NET 11) |
| **Chrysalis.Plutus** | Pure C# UPLC interpreter — 999/999 conformance tests, no native dependencies |
| **Chrysalis.Wallet** | BIP-39 mnemonic, BIP-32 HD key derivation, Bech32 addresses |
| **Chrysalis.Crypto** | Ed25519 signatures and BLS12-381 for Plutus |

These are SAIB's NuGet ids. SAIB also owns the older `Chrysalis.Cbor.CodeGen`, which the generator inside `Chrysalis.Codec` replaces. `Chrysalis.Cbor` on NuGet belongs to another owner and is not part of Chrysalis.

See [Packages](docs/migration/X23.md) for the package and namespace changes.

## UTxO RPC

### Usage

Install the optional package; the existing providers gain no gRPC dependency.

```csharp
using Chrysalis.Codec;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Providers;

using UtxoRpc provider = new(new Uri("http://localhost:50051"), NetworkType.Preprod);
ICardanoDataProvider data = provider; // Pass data to the transaction builder.
// Or register one shared instance through dependency injection:
services.AddUtxoRpcProvider(configuration);
```

Wait with `await provider.WaitForConfirmationAsync(txId, cancellationToken)`.
Give the token a time limit: this reports only the server's view; on Dolos it tracks
transactions submitted through that server, and a dropped transaction is never reported.

Set the endpoint and network explicitly. Headers are optional, for example in `appsettings.json`:

```json
{
  "UtxoRpcEndpoint": "http://localhost:50051",
  "NetworkType": "Preprod",
  "UtxoRpcHeaders": { "dmtr-api-key": "YOUR_API_KEY" }
}
```

For environment-based configuration, use `env 'UtxoRpcHeaders__dmtr-api-key=YOUR_API_KEY' dotnet run`;
`export` cannot set a variable whose name contains `-`. The application must load environment variables into its configuration.

### Limits

Calls and pages do not share a snapshot. An accepted submission is in the server's mempool, not yet on chain.
A server can return only the transaction history it retains, and may refuse a script transaction the node accepts.
The provider does not check the server's network: choose the matching `NetworkType` yourself.
`MaximumEpoch` is unknown on Dolos 1.6.3. That version also sends stale `MinPoolCost` and memory limits in
`MaxTxExUnits` and `MaxBlockExUnits` ([Dolos #1378](https://github.com/txpipe/dolos/issues/1378), fixed upstream for 1.6.4).
The provider passes on what the server sends and corrects nothing.

### Live validation

Reads, submission and confirmation have run against Dolos 1.6.3 on preprod over plaintext HTTP/2,
including a confirmed self-transfer. TLS, header-authenticated endpoints, other servers and mainnet
have not been verified for this package.

## Blueprint Codegen

Drop an Aiken-compiled `plutus.json` into your project and get fully typed, serializable C# types at compile time.

```xml
<!-- .csproj -->
<ItemGroup>
  <PackageReference Include="Chrysalis.Codec" Version="*-*" />
  <AdditionalFiles Include="plutus.json" />
</ItemGroup>
```

The source generator reads [CIP-0057](https://cips.cardano.org/cip/CIP-0057) blueprint schemas and emits records with full CBOR serialization (an inline list, map, constructor or anyOf field is `PlutusData`) — types appear in IntelliSense immediately:

```csharp
using MyProject.Blueprint;

// Construct from values — serializes byte-identical to Aiken's cbor.serialise
var credential = VerificationKeyCredential.Create(PlutusBoundedBytes.Create(keyHash));
var address = Address.Create(credential, None<ICredential>.Create());
var datum = SimpleDatum.Create(address, PlutusInt.Create(1_000_000),
    PlutusBoundedBytes.Create(tag), PlutusTrue.Create());

byte[] cbor = CborSerializer.Serialize(datum);

// Deserialize back into the generated type
SimpleDatum decoded = CborSerializer.Deserialize<SimpleDatum>(cbor);
```

Each validator becomes a class named after its title (`pool.pool.spend` → `PoolPoolSpend`) with `CompiledCode`, `PlutusVersion`, `Script`, `Hash` and its addresses (`MainnetAddress`, `TestnetAddress`, `GetAddress`); the addresses are generated when the project references `Chrysalis.Wallet`. `Script`, and the constructor of a validator with parameters, exist only when `preamble.plutusVersion` is `v1`, `v2` or `v3`; otherwise the generator reports warning `BLUEPRINT004`. A validator without parameters has them as static members. A validator with parameters is created with them, in blueprint order, and its script, hash and addresses are those of the code with the parameters applied; this needs `Chrysalis.Tx` as well (the `Chrysalis` package brings both). A project without `Chrysalis.Tx` still builds: such a validator then keeps only `CompiledCode` and `PlutusVersion`, and the generator reports warning `BLUEPRINT003`.

```csharp
// Without parameters: static members
var marketAddress = MarketMarketSpend.TestnetAddress;

// With parameters: create it with them (pool.Script for the witness, pool.Hash as its script hash)
var pool = new PoolPoolSpend(PlutusBoundedBytes.Create(policyId));
var poolAddress = pool.TestnetAddress;
```

<details>
<summary>Define types manually (without a blueprint)</summary>

```csharp
[PlutusData(0)]
public partial record MyDatum(
    [CborOrder(0)] byte[] Owner,
    [CborOrder(1)] ulong Amount
) : CborRecord;

[CborSerializable]
[CborUnion]
public abstract partial record MyRedeemer : CborRecord;

[PlutusData(0)]
public partial record Spend([CborOrder(0)] long OutputIndex) : MyRedeemer;

[PlutusData(1)]
public partial record Cancel() : MyRedeemer;
```

If a `[CborUnion]` needs a wire discriminator the generator cannot infer, declare `public static MyRedeemer Read(ReadOnlyMemory<byte> data, out int bytesConsumed)` on that partial union type. Return the union type by value and select the concrete reader from the wire bytes. The generator still supplies `Read(data)` and `Write`; a declared reader with the wrong signature reports `CHCB003`. A generated parent union selects among the flattened concrete cases without calling a child union’s declared reader; declare the parent reader too if it must use the child’s discriminator.

</details>

## Transaction Building

```csharp
TransactionBuilder builder = TransactionBuilder.Create(pparams);

builder.AddInput("a1b2c3d4...#0");

builder.AddOutput("addr_test1qz...", Lovelace.Create(5_000_000))
    .WithInlineDatum(myDatum)
    .WithMinAda(pparams.AdaPerUTxOByte)
    .Add();

// Multi-asset outputs
OutputValue value = Lovelace.Create(2_000_000);
value = value.WithToken(policyHex, assetNameHex, 100);
builder.AddOutput("addr_test1qz...", value).Add();

// Minting
builder.AddMint(PolicyId.Parse(policyHex), assetNameHex, 1_000);

// Sign and submit
Transaction signed = tx.Sign(paymentKey, stakeKey);
TxId txId = await provider.SubmitTransactionAsync(signed);
```

<details>
<summary>Value arithmetic</summary>

```csharp
OutputValue total = value1.Merge(value2);
OutputValue remaining = total.Subtract(spent);
ulong? qty = value.QuantityOf(policyHex, assetNameHex);
Dictionary<string, ulong> assets = value.ToAssetDictionary();
```

</details>

<details>
<summary>Read inline datums</summary>

```csharp
if (output.TryGetInlineDatum<MyDatum>(out MyDatum? datum)) { /* use datum */ }
ReadOnlyMemory<byte>? rawCbor = output.InlineDatumRaw;
```

</details>

## Wallet

```csharp
Mnemonic mnemonic = Mnemonic.Generate(24);

PrivateKey accountKey = mnemonic.GetRootKey().DeriveCardanoAccountKey();
PrivateKey paymentKey = accountKey.DerivePaymentKey();
PublicKey stakingPub = accountKey.DeriveStakeKey().GetPublicKey();

Address address = Address.FromPublicKeys(
    NetworkType.Testnet, AddressType.BasePayment,
    paymentKey.GetPublicKey(), stakingPub);
```

## Node Communication

```csharp
// N2C: local node via Unix socket
NodeClient node = await NodeClient.ConnectAsync("/ipc/node.socket", NetworkType.Preprod);

var tip = await node.LocalStateQuery.GetTipAsync();
var utxos = await node.LocalStateQuery.GetUtxosByAddressAsync([addressBytes]);
await node.LocalTxSubmit.SubmitTxAsync(signedTxBytes);

// N2N: remote node via TCP with pipelined sync
PeerClient peer = await PeerClient.ConnectAsync("relay.cardano.org", 3001, NetworkType.Preprod);
await peer.ChainSync.FindIntersectionAsync([Point.Origin], ct);
```

## Plutus VM

Pure managed UPLC interpreter — no Haskell, no Rust, no FFI. **999/999 conformance tests** covering Plutus V1-V3, all 94 builtins, and BLS12-381 cryptographic primitives.

```csharp
IReadOnlyList<EvaluationResult> results = ScriptContextBuilder.EvaluateTx(
    body, witnessSet, utxos, SlotNetworkConfig.Preview);

foreach (var r in results)
    Console.WriteLine($"[{r.RedeemerTag}:{r.Index}] mem={r.ExUnits.Mem} steps={r.ExUnits.Steps}");
```

The transaction builder uses the VM automatically — no external evaluator needed.

## Performance

Benchmarks against [Pallas](https://github.com/txpipe/pallas) (Rust) and [Gouroboros](https://github.com/blinklabs-io/gouroboros) (Go) on Conway-era blocks.

**N2N (TCP) — Pipelined ChainSync from origin:**

| | Headers Only | Full Blocks + Deser |
|---|---|---|
| **Chrysalis (.NET)** | **~35,000 blk/s** | **~9,500 blk/s** |
| **Gouroboros (Go)** | ~15,000 blk/s | N/A |
| **Pallas (Rust)** | N/A | ~720 blk/s |

**N2C (Unix Socket) — 10,000 blocks, sequential:**

| | With Deserialization | Network Only |
|---|---|---|
| **Chrysalis (.NET)** | ~3,050 blk/s | ~3,080 blk/s |
| **Pallas (Rust)** | ~3,040 blk/s | ~3,010 blk/s |
| **Gouroboros (Go)** | ~2,600 blk/s | — |

N2C is bottlenecked by the node — all three converge around the same throughput. Chrysalis and Pallas are neck and neck.

<details>
<summary>How it's fast</summary>

- **Batch burst pipelining** — send N header requests, drain N responses, BlockFetch the batch
- **Zero-copy deserialization** — `ReadOnlyMemory<byte>` throughout, no intermediate allocations
- **Source-generated CBOR dispatch** — compile-time probe-based union resolution via PeekState/PeekTag
- **System.IO.Pipelines** — backpressure-aware async I/O with minimal buffer copies

AMD Ryzen 9 9900X3D, .NET 10. Full results in [`benchmarks/BENCHMARKS.md`](benchmarks/BENCHMARKS.md).
</details>

## Era Support

| Era | Serialization | Block Processing | Tx Building | Script Eval |
|---|:---:|:---:|:---:|:---:|
| **Byron** | ✅ | ✅ | — | — |
| **Shelley** | ✅ | ✅ | ✅ | — |
| **Allegra** | ✅ | ✅ | ✅ | — |
| **Mary** | ✅ | ✅ | ✅ | — |
| **Alonzo** | ✅ | ✅ | ✅ | ✅ |
| **Babbage** | ✅ | ✅ | ✅ | ✅ |
| **Conway** | ✅ | ✅ | ✅ | ✅ |

## Contributing

1. Fork the repository
2. Create a feature branch: `git checkout -b feature/my-feature`
3. Commit your changes: `git commit -m 'feat: add my feature'`
4. Push and open a Pull Request

## License

MIT — see [LICENSE.md](LICENSE.md).

---

<div align="center">
  <p>Built by <a href="https://saib.dev">SAIB Inc</a> for the Cardano community</p>
</div>
