# Chrysalis

**A native .NET toolkit for Cardano blockchain development**

[![NuGet](https://img.shields.io/nuget/vpre/Chrysalis.svg?style=flat-square)](https://www.nuget.org/packages/Chrysalis) [![License](https://img.shields.io/badge/License-MIT-blue.svg?style=flat-square)](https://github.com/SAIB-Inc/Chrysalis/blob/main/LICENSE.md) [![Stars](https://img.shields.io/github/stars/SAIB-Inc/Chrysalis.svg?style=flat-square)](https://github.com/SAIB-Inc/Chrysalis/stargazers) [![.NET](https://img.shields.io/badge/.NET-11.0-512BD4?style=flat-square)](https://dotnet.microsoft.com/download) [![Cardano](https://img.shields.io/badge/Cardano-Compatible-0033AD?style=flat-square)](https://cardano.org/)

CBOR serialization, transaction building, wallet management, Ouroboros mini-protocols, and a pure managed Plutus VM — everything you need to build on Cardano in .NET.

## Installation

Every package targets `net11.0`: you need the .NET 11 SDK, and a project that targets `net11.0`.

```bash
dotnet add package Chrysalis --prerelease
```

In a project file the same is `<PackageReference Include="Chrysalis" Version="*-*" />`, where `*-*` takes the newest version, prereleases too; one such line per package.

Or install individual packages:

```bash
dotnet add package Chrysalis.Codec   --prerelease   # CBOR serialization + source generation
dotnet add package Chrysalis.Network --prerelease   # Ouroboros mini-protocols (N2C/N2N)
dotnet add package Chrysalis.Tx      --prerelease   # Transaction building + fee calculation
dotnet add package Chrysalis.Wallet  --prerelease   # Key management + address handling
dotnet add package Chrysalis.Plutus  --prerelease   # Pure managed UPLC/CEK machine
dotnet add package Chrysalis.Tx.Providers.Blockfrost --prerelease # Blockfrost API provider
dotnet add package Chrysalis.Tx.Providers.Koios --prerelease # Koios provider
dotnet add package Chrysalis.Tx.Providers.Kupmios --prerelease # Kupo/Ogmios provider
dotnet add package Chrysalis.Tx.Providers.Ouroboros --prerelease # Local-node provider
dotnet add package Chrysalis.Tx.Providers.UtxoRpc --prerelease # Optional UTxO RPC provider
```

With `ImplicitUsings` on, `Chrysalis.Codec`, `Chrysalis.Network`, `Chrysalis.Tx` and `Chrysalis.Wallet` each add a set of their namespaces as global usings to a project that references them directly, and `Chrysalis` adds those of all four (the [migration guide](https://github.com/SAIB-Inc/Chrysalis/blob/v2.0.1-alpha/docs/MIGRATION.md#1-packages-and-setup) lists them); `<ChrysalisImplicitUsings>false</ChrysalisImplicitUsings>` in the project turns them off.

## Packages

| Package | Description |
|---|---|
| **Chrysalis** | Umbrella package: one reference for the main libraries |
| **Chrysalis.Codec** | Attribute-driven CBOR serialization with source-generated encoders/decoders |
| **Chrysalis.Network** | Ouroboros N2C/N2N mini-protocols with pipelined ChainSync + BlockFetch |
| **Chrysalis.Tx** | Transaction building, fee and collateral calculation, Plutus script evaluation |
| **Chrysalis.Tx.Providers.Blockfrost** | Blockfrost API data provider for `Chrysalis.Tx`: blockfrost.io or a compatible server |
| **Chrysalis.Tx.Providers.Koios** | Koios data provider for `Chrysalis.Tx` |
| **Chrysalis.Tx.Providers.Kupmios** | Kupo/Ogmios data provider for `Chrysalis.Tx` |
| **Chrysalis.Tx.Providers.Ouroboros** | Local-node data provider for `Chrysalis.Tx` |
| **Chrysalis.Tx.Providers.UtxoRpc** | Optional UTxO RPC data provider for `Chrysalis.Tx` (.NET 11) |
| **Chrysalis.Plutus** | Pure C# UPLC interpreter — 2,101/2,101 conformance tests, no native dependencies |
| **Chrysalis.Wallet** | BIP-39 mnemonic, BIP-32 HD key derivation, Bech32 addresses |
| **Chrysalis.Crypto** | Ed25519 signatures and BLS12-381 for Plutus |

These are SAIB's NuGet ids. `Chrysalis.Cbor` on NuGet belongs to another owner and is not part of Chrysalis.

`Chrysalis.Tx.Providers.Blockfrost` speaks the Blockfrost API, which other servers offer too: Demeter by TxPipe, Dolos, or your own. Pass that server's base address, with `/api/v0` only if the server has it. blockfrost.io's own service ends: Preview on 15 December 2026, Preprod on 30 December 2026, Mainnet on 31 January 2027.

Moving from 1.x? The [migration guide](https://github.com/SAIB-Inc/Chrysalis/blob/v2.0.1-alpha/docs/MIGRATION.md) lists the package, namespace and API changes.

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

The source generator reads [CIP-0057](https://cips.cardano.org/cip/CIP-0057) blueprint schemas and emits records with full CBOR serialization (an inline list, map, constructor or anyOf field is `PlutusData`, and so is a type of CIP-57's seven builtin `dataType`s, such as `#integer`) — types appear in IntelliSense immediately:

```csharp
using MyProject.Blueprint;
using Address = MyProject.Blueprint.Address;

// Construct from values: the bytes of Aiken's cbor.serialise (for a list, see below)
var credential = VerificationKeyCredential.Create(PlutusBoundedBytes.Create(keyHash));
var address = Address.Create(credential, None<ICredential>.Create());
var datum = SimpleDatum.Create(address, PlutusInt.Create(1_000_000),
    PlutusBoundedBytes.Create(tag), PlutusTrue.Create());

byte[] cbor = CborSerializer.Serialize(datum);

// Deserialize back into the generated type
SimpleDatum decoded = CborSerializer.Deserialize<SimpleDatum>(cbor);
```

`CborList.Create` writes a list definite (`81…`), but Aiken and the node write a non-empty list indefinite (`9F…FF`) and an empty one as `80`: pass `isIndefinite: true` for a non-empty list only. A type you write yourself, as below, writes its constructor fields definite unless it has `[CborIndefinite]` (not for a constructor without fields); generated types have it. A hash checked on chain against `cbor.serialise` needs both, or hash `UplcData.FromCbor(cbor).ToCbor()` from `Chrysalis.Plutus`, which writes the node's form.

Each validator becomes a class named after its title (`pool.pool.spend` → `PoolPoolSpend`) with `CompiledCode`, `PlutusVersion`, `Script`, `Hash` and its addresses (`MainnetAddress`, `TestnetAddress`, `GetAddress`); the addresses are generated when the project references `Chrysalis.Wallet`. `Script`, and the constructor of a validator with parameters, exist only when `preamble.plutusVersion` is `v1`, `v2` or `v3`; otherwise the generator reports warning `BLUEPRINT004`. Under such a version a `compiledCode` or `hash` that is not hex is left out of its class (a `hash` that is not hex takes the addresses with it), and the generator reports warning `BLUEPRINT006`. A validator without parameters has them as static members. A validator with parameters is created with them, in blueprint order, and its script, hash and addresses are those of the code with the parameters applied; this needs `Chrysalis.Tx` as well (the `Chrysalis` package brings both). A project without `Chrysalis.Tx` still builds: such a validator then keeps only `CompiledCode` and `PlutusVersion`, and the generator reports warning `BLUEPRINT003`.

```csharp
// Without parameters: static members
var marketAddress = MarketMarketSpend.TestnetAddress;

// With parameters: create it with them (pool.Script for the witness, pool.Hash as its script hash)
var pool = new PoolPoolSpend(PlutusBoundedBytes.Create(policyId));
var poolAddress = pool.TestnetAddress;
```

### Define types without a blueprint

```csharp
[PlutusData(0)]
[CborIndefinite]
public partial record MyDatum(
    [CborOrder(0)] byte[] Owner,
    [CborOrder(1)] ulong Amount
) : CborRecord;

[CborSerializable]
[CborUnion]
public abstract partial record MyRedeemer : CborRecord;

[PlutusData(0)]
[CborIndefinite]
public partial record Spend([CborOrder(0)] long OutputIndex) : MyRedeemer;

[PlutusData(1)]
public partial record Cancel() : MyRedeemer;
```

If a `[CborUnion]` needs a wire discriminator the generator cannot infer, declare `public static MyRedeemer Read(ReadOnlyMemory<byte> data, out int bytesConsumed)` on that partial union type. Return the union type by value and select the concrete reader from the wire bytes. The generator still supplies `Read(data)` and `Write`; a declared reader with the wrong signature reports `CHCB003`. A generated parent union selects among the flattened concrete cases without calling a child union’s declared reader; declare the parent reader too if it must use the child’s discriminator.

## Transaction Building

This is the `TxBuilder` part of [samples/SendAda](https://github.com/SAIB-Inc/Chrysalis/blob/v2.0.1-alpha/samples/SendAda/Program.cs), whose project references `Chrysalis.Tx` and `Chrysalis.Tx.Providers.Kupmios` with `ImplicitUsings` on. The same sample builds the payment with `TransactionBuilder` and `CalculateFee`, and with a template. The other [samples](https://github.com/SAIB-Inc/Chrysalis/tree/v2.0.1-alpha/samples) mint a token, spend from a Plutus script, submit through a node and more.

```csharp
using System.Globalization;
using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Wallet;

if (args.Length != 4 || Environment.GetEnvironmentVariable("CHRYSALIS_MNEMONIC") is not { } words)
{
    Console.WriteLine("usage: SendAda <kupo url> <ogmios url> <recipient address> <lovelace>, with the wallet's words in CHRYSALIS_MNEMONIC");
    return 0;
}

// The wallet's first address on preview, from its words.
// For a new wallet, call Mnemonic.Generate() (Chrysalis.Wallet.Models.Keys) once, save its Words in a secret place (nothing else restores the wallet), and fund the address first.
HdWallet wallet = HdWallet.FromMnemonic(words, NetworkType.Preview);
string sender = wallet.Address.ToBech32();
ulong lovelace = ulong.Parse(args[3], CultureInfo.InvariantCulture);
using Kupmios provider = new(args[0], args[1], NetworkType.Preview);
List<ResolvedInput> utxos = await provider.GetUtxosAsync([sender]);

// TxBuilder chooses the inputs, prices the fee and adds the change.
Transaction tx = await new TxBuilder(provider)
    .AddUnspentOutputs(utxos)
    .PayLovelace(args[2], lovelace)
    .SetChangeAddress(sender)
    .CompleteAsync();
TxId txId = await provider.SubmitTransactionAsync(tx.Sign(wallet));
Console.WriteLine($"TxBuilder: submitted {txId}, fee {tx.Body.Fee}");

// Wait for the chain: once the transaction is on it, the sender's outputs no longer hold its inputs. The wait gives up after ten minutes;
// another transaction that spends the same inputs ends it too.
using CancellationTokenSource limit = new(TimeSpan.FromMinutes(10));
while ((await provider.GetUtxosAsync([sender], limit.Token)).Exists(utxo => tx.Body.Inputs.Contains(utxo.Outref)))
{
    await Task.Delay(TimeSpan.FromSeconds(10), limit.Token);
}
Console.WriteLine("TxBuilder: on the chain");
return 0;
```

To wait for the first deposit, repeat `await provider.GetUtxosAsync([sender])`, with a `Task.Delay` between, until its list is not empty.

`Kupmios` needs a [Cardano node](https://github.com/IntersectMBO/cardano-node), of a public network or a private test chain, with [Kupo](https://github.com/CardanoSolutions/kupo) and [Ogmios](https://github.com/CardanoSolutions/ogmios) running beside it. A private network, or a test network other than Preview and Preprod, is `NetworkType.Testnet`, and only `Ouroboros`, `NodeClient` and `PeerClient` want its magic number: the wallet, the builder and the other providers ask none. So the payment above takes no magic number: on such a network it needs only `NetworkType.Testnet` in place of `NetworkType.Preview`.

With Blockfrost, an address read can return an output without its reference script: the service may give that script's hash as null. The node refuses a transaction that spends such an output, for too small a fee (`FeeTooSmallUTxO`). Read an output that may hold a reference script with `GetUtxoByOutRefAsync`, which returns the script.

### Dijkstra transactions

The builders write the Conway form unless `SetEra(Era.Dijkstra)` asks for the Dijkstra form, which a network takes from protocol version 12:

```csharp
using Chrysalis.Codec.Types.Cardano.Core;

Transaction tx = await new TxBuilder(provider)
    .SetEra(Era.Dijkstra)
    .AddUnspentOutputs(utxos)
    .PayLovelace(recipient, 5_000_000)
    .SetChangeAddress(sender)
    .CompleteAsync();
```

A template takes it in a pre-build hook: `.AddPreBuildHook((builder, _, _) => builder.SetEra(Era.Dijkstra))`. From protocol version 12, in either form, a stake registration or deregistration states its deposit, as `AddRegisterStake(credential, deposit)` does, and a script that the witness set holds is not also the reference script of one of the transaction's own outputs: deploy it in a transaction of its own. The library does not run a Plutus V4 script: give its units with `UseEvaluator` or `SetRedeemers`. Sub-transactions, guards and direct deposits are read and not built.

### Value arithmetic

```csharp
ulong coin = utxo.Output.Amount.Lovelace; // an output's ada, in lovelace (Amount and Lovelace: using Chrysalis.Codec)
OutputValue total = value1.Merge(value2);
OutputValue remaining = total.Subtract(spent);
ulong? qty = value.QuantityOf(policyHex, assetNameHex);
Dictionary<string, ulong> assets = value.ToAssetDictionary();
```

### Read inline datums

```csharp
if (output.TryGetInlineDatum<MyDatum>(out MyDatum? datum)) { /* use datum */ }
ReadOnlyMemory<byte>? rawCbor = output.InlineDatumRaw;
```

## Wallet

```csharp
Mnemonic mnemonic = Mnemonic.Generate(24); // 24 English words, as Generate() gives with no argument

PrivateKey accountKey = mnemonic.GetRootKey().DeriveCardanoAccountKey();
PrivateKey paymentKey = accountKey.DerivePaymentKey();
PublicKey stakingPub = accountKey.DeriveStakeKey().GetPublicKey();

Address address = Address.FromPublicKeys(
    NetworkType.Testnet, AddressType.Base,
    paymentKey.GetPublicKey(), stakingPub);
```

### Sign and verify a CIP-8 message

```csharp
using Chrysalis.Wallet.CIPs.CIP8.Extensions;
using Chrysalis.Wallet.CIPs.CIP8.Models;
using Chrysalis.Wallet.CIPs.CIP8.Signers;

EdDsaCoseSigner signer = new();
byte[] payload = "Hello, Cardano!"u8.ToArray();
CoseSign1 message = signer.BuildCoseSign1(payload, paymentKey, address: address);
string text = message.ToCip8Format(); // "cms_..."
CoseSign1 parsed = CoseSign1.FromCip8Format(text);
bool valid = signer.VerifyCoseSign1(parsed, paymentKey.GetPublicKey(), payload: payload);
```

## Node Communication

```csharp
using Chrysalis.Network.Cbor.LocalTxSubmit;
using Chrysalis.Network.Cbor.LocalTxSubmit.Failures;
using Chrysalis.Network.MiniProtocols.Extensions;
// N2C: local node via Unix socket
NodeClient node = await NodeClient.ConnectAsync("/ipc/node.socket", NetworkType.Preprod);

var tip = await node.LocalStateQuery.GetTipAsync();
var utxos = await node.LocalStateQuery.GetUtxosByAddressAsync([addressBytes]);
var accounts = await node.LocalStateQuery.GetStakeAccountsAsync([stakeCredential]); // rewards and pool of each credential
var votes = await node.LocalStateQuery.GetVoteDelegationsAsync([stakeCredential]); // the DRep each credential votes with
var dreps = await node.LocalStateQuery.GetDRepStatesAsync([]); // an empty list asks for every DRep
var result = await node.LocalTxSubmit.SubmitTxAsync(new SubmitTx(0, new EraTx(6, new CborEncodedValue(signedTxBytes)))); // era 6 is Conway
if (result is RejectTx rejected)
{
    foreach (TransactionFailure failure in rejected.ReadFailures())
    {
        Console.WriteLine(failure switch
        {
            FeeTooSmall fee => $"the fee is {fee.Supplied}, the node wants {fee.Expected}",
            UtxoFailure => failure.GetType().Name,
            _ => rejected.Describe()
        });
    }
}

// N2N: remote node via TCP with pipelined sync
PeerClient peer = await PeerClient.ConnectAsync("relay.cardano.org", 3001, NetworkType.Preprod);

// Hand a signed transaction to the relay: no node of your own. It asks 60 seconds after StartAsync, so start early.
await peer.TxSubmission.StartAsync(ct);
bool taken = await peer.TxSubmission.SubmitAsync(new EraTx(6, new CborEncodedValue(signedTxBytes)), ct);

await foreach (ChainEvent next in peer.Follow(Point.Origin, ct))
{
    // A Dijkstra block with a Leios certificate comes with the transactions of its endorser block
    if (next is RollForward { Block: DijkstraBlock block }) { foreach (DijkstraBlockTransaction tx in block.Body.Transactions) { Index(tx); } }
}
```

## Node Compatibility

`NodeClient` offers node-to-client versions 16 to 23 and `PeerClient` node-to-node versions 11 to 16; the node picks one. A node of 11.2.x or older with experimental protocols switched on, as on DijkstraNet, knows an older version 16 and refuses `PeerClient`. Each row is proved by tests that read bytes captured from that node and committed to this repository.

| Node | Connection | Era, protocol version | What works |
|---|---|---|---|
| 11.1.3 on Preprod | node-to-client, versions 20 and 22 | Conway, 11.0 | Chain sync, the tip, era, protocol parameter and UTxO queries, transaction submission and the mempool monitor ([captures](https://github.com/SAIB-Inc/Chrysalis/blob/v2.0.1-alpha/src/Chrysalis.Network.Tests/Fixtures/Preprod/README.md)) |
| 11.1.3 on Preprod | node-to-node | Conway, 11.0 | Block fetch (same captures) |
| 11.2.1 on a private network | node-to-client, version 23 only | | The handshake; the node refuses Chrysalis 1.7.14, which stops at version 20 ([captures](https://github.com/SAIB-Inc/Chrysalis/blob/v2.0.1-alpha/src/Chrysalis.Network.Tests/Fixtures/Handshake/README.md)) |
| 11.2.1 on DijkstraNet | both; node-to-node with a version table that stops at 15 | Conway, then Dijkstra, 12.0 | Blocks on both sides of the fork and the protocol parameter query ([captures](https://github.com/SAIB-Inc/Chrysalis/blob/v2.0.1-alpha/src/Chrysalis.IntegrationTests/Golden/Dijkstra/README.md)) |

The [integration tests](https://github.com/SAIB-Inc/Chrysalis/blob/v2.0.1-alpha/src/Chrysalis.IntegrationTests/README.md) make the same calls against a running node and compare its answers with `cardano-cli`; for the proposals they check only that the answer reads. The [devnet workflow](https://github.com/SAIB-Inc/Chrysalis/blob/v2.0.1-alpha/.github/workflows/devnet.yml) runs them on every pull request against node 11.1.3, at protocol versions 10 and 11.

- `LocalTxMonitor.GetMeasuresAsync` needs version 20. On versions 16 to 19 it throws `N2CVersionNotSupportedException` and sends nothing.
- In the Dijkstra era, from node 12.0.0 on, `LocalTxMonitor.NextTxAsync` gives a transaction as a block holds it, the validity flag last: read it as `DijkstraBlockTransaction`.
- `GetProposalsAsync` needs version 17 and `GetStakeDistributionAsync` version 21; below that they throw `N2CVersionNotSupportedException` and send nothing. `GetProposalsAsync` answers from the copy the ledger takes at each epoch boundary: a proposal or a vote of the current epoch is not in it yet.
- `TxSubmission.SubmitAsync` completes when the peer is done with the transaction. No peer says whether its mempool accepted it, and no answer means nothing: look for it on the chain, with a deadline, as a dropped transaction never appears.
- What a transaction still meets on a network past the Dijkstra fork is in [docs/known-issues.md](https://github.com/SAIB-Inc/Chrysalis/blob/v2.0.1-alpha/docs/known-issues.md#a-network-past-the-dijkstra-fork).
- The stake account, vote delegation, DRep state, proposals and stake distribution helpers read Conway and Dijkstra; in an earlier era they throw `InvalidOperationException` after the era query and do not send their own query.
- Limits of the CBOR codec are in [docs/known-issues.md](https://github.com/SAIB-Inc/Chrysalis/blob/v2.0.1-alpha/docs/known-issues.md).

## Plutus VM

Pure managed UPLC interpreter — no Haskell, no Rust, no FFI. **2,101/2,101 conformance tests**, including BLS12-381 cryptographic primitives.

```csharp
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.Types;
using Chrysalis.Plutus.VM.Models;

// EvaluateTx takes the Conway cases of the body and witness set, not the unions tx.Body and tx.Witnesses.
if (tx.Body is not ConwayTransactionBody body || tx.Witnesses is not PostAlonzoTransactionWitnessSet witnessSet) { return; }

// The network's cost models, protocol version and maximum units, from its protocol parameters.
ExUnits maximum = pparams.MaxTxExUnits!.Value;
IReadOnlyList<EvaluationResult> results = ScriptContextBuilder.EvaluateTx(
    body, witnessSet, utxos, SlotNetworkConfig.Preview,
    pparams.CostModelsForScriptLanguage, (int)pparams.ProtocolVersion!.Value.Major,
    new ExBudget(Cpu: (long)maximum.Steps, Mem: (long)maximum.Mem));

foreach (var r in results)
    Console.WriteLine($"[{r.RedeemerTag}:{r.Index}] mem={r.ExUnits.Mem} steps={r.ExUnits.Steps}");
```

Without cost models a Plutus V3 script at protocol version 11 is priced with the model compiled into the library, which can fall behind the network's after a vote, and any other script fails; without a budget the scripts are measured with no limit.

The transaction builder uses the VM automatically — no external evaluator needed.

## Performance

- **Batch burst pipelining** — send N header requests, drain N responses, BlockFetch the batch
- **Zero-copy deserialization** — `ReadOnlyMemory<byte>` throughout, no copies of the input
- **Source-generated CBOR dispatch** — compile-time probe-based union resolution via PeekState/PeekTag
- **System.IO.Pipelines** — backpressure-aware async I/O with minimal buffer copies

The benchmarks and how to run them are in [`benchmarks/README.md`](https://github.com/SAIB-Inc/Chrysalis/blob/v2.0.1-alpha/benchmarks/README.md).

## Era Support

| Era | Serialization | Block Processing | Tx Building | Script Eval |
|---|:---:|:---:|:---:|:---:|
| **Byron** | ✅ | ✅ | — | — |
| **Shelley** | ✅ | ✅ | — | — |
| **Allegra** | ✅ | ✅ | — | — |
| **Mary** | ✅ | ✅ | — | — |
| **Alonzo** | ✅ | ✅ | — | — |
| **Babbage** | ✅ | ✅ | — | — |
| **Conway** | ✅ | ✅ | ✅ | ✅ |
| **Dijkstra** | ✅ | ✅ | ✅ without sub-transactions and guards | ✅ Plutus V1 to V3 |

## Contributing

1. Fork the repository
2. Create a feature branch: `git checkout -b feature/my-feature`
3. Commit your changes: `git commit -m 'feat: add my feature'`
4. Push and open a Pull Request

Report a fault that can put coins or keys at risk, or bring down a program, privately as [SECURITY.md](https://github.com/SAIB-Inc/Chrysalis/blob/v2.0.1-alpha/SECURITY.md) says, never in a public issue; any other fault is welcome in an issue or a pull request.

## License

MIT — see [LICENSE.md](https://github.com/SAIB-Inc/Chrysalis/blob/main/LICENSE.md).
