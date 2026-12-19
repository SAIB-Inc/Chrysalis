# A1-EDGES: names, packaging and calls that changed

Types moved to another namespace, one package is gone, a set of names changed, and some calls now take what they used to default: a network, a URL, a magic. Almost every change below is a compile error until you apply it, so the build lists your call sites; the search at the end finds them first. The ones that can compile and mean something else are `Tip.Slot`, the text of `DerivationType`, `PublicKey.ToHex()`, `NetworkMagic` read before a client starts, and a write to an array that a key or an `Address` used to share. Four compile and throw at run time: `ConnectAsync(path, 0)`, an empty `url` given to `Blockfrost`, a configuration without `NetworkType`, and a Blockfrost configuration without `BlockfrostUrl`.

## NetworkType and NetworkProtocolMagic

`NetworkType` and `NetworkProtocolMagic` are now in `Chrysalis.Codec`; they were in `Chrysalis.Wallet.Models.Enums`. The members and values are unchanged.

```csharp
// Before
using Chrysalis.Wallet.Models.Enums;

// After
using Chrysalis.Codec;
```

A file that still uses `AddressType` or `DerivationType` keeps the `Chrysalis.Wallet.Models.Enums` using as well; those enums did not move.

## Network magic

`Ouroboros.GetNetworkMagic(NetworkType)` is gone. `GetNetworkMagic` is an extension method on `NetworkType` in `Chrysalis.Codec`.

```csharp
// Before
ulong magic = Ouroboros.GetNetworkMagic(NetworkType.Preprod);

// After
ulong magic = NetworkType.Preprod.GetNetworkMagic();
```

It returns the same magics for `Mainnet`, `Preprod` and `Preview`, and throws `ArgumentOutOfRangeException` for any other network. The message is now `Only Mainnet, Preprod and Preview have a fixed network magic.`; it no longer adds `; pass another network's magic to the constructor`.

## Opening a node connection

The four `ConnectAsync` forms that open a connection without a handshake, the socket form and the host and port form of `NodeClient` and of `PeerClient`, are now `OpenAsync`. The parameters and the behaviour are the same. Call `StartAsync` before any mini-protocol.

```csharp
// Before
NodeClient node = await NodeClient.ConnectAsync("/ipc/node.socket");
await node.StartAsync(networkMagic);

PeerClient peer = await PeerClient.ConnectAsync("relay.cardano.org", 3001);
await peer.StartAsync(networkMagic);

// After
NodeClient node = await NodeClient.OpenAsync("/ipc/node.socket");
await node.StartAsync(networkMagic);

PeerClient peer = await PeerClient.OpenAsync("relay.cardano.org", 3001);
await peer.StartAsync(networkMagic);
```

`ConnectAsync` now opens and starts in one call, and takes the network:

```csharp
NodeClient node = await NodeClient.ConnectAsync("/ipc/node.socket", NetworkType.Preprod);

PeerClient peer = await PeerClient.ConnectAsync("relay.cardano.org", 3001, NetworkType.Preprod);
```

The network is `Mainnet`, `Preprod` or `Preview`; any other, the literal `0` (`NetworkType.Testnet`) included, throws `ArgumentOutOfRangeException` before it connects. A private network uses `OpenAsync` and then `StartAsync(magic)`, or, on `NodeClient`, a `ConnectAsync` that takes an `N2CVersionTable` in place of the network. A client that fails to start is disposed.

## StartAsync and the version tables

`NodeClient.StartAsync`, `PeerClient.StartAsync`, `VersionTables.N2cV10AndAbove` and `VersionTables.N2nV11AndAbove` no longer default the magic to 2, the magic of Preview.

```csharp
// Before
await node.StartAsync();
N2CVersionTable table = VersionTables.N2cV10AndAbove();

// After
await node.StartAsync(NetworkType.Preview.GetNetworkMagic());
N2CVersionTable table = VersionTables.N2cV10AndAbove(NetworkType.Preview.GetNetworkMagic());
```

`NodeClient.NetworkMagic` and `PeerClient.NetworkMagic` read 2 before the client started; they now read 0 until `StartAsync` runs. `NodeClient.NetworkMagic` has lost its public setter.

## The generator comes with Chrysalis.Codec

The source generator that serializes `[CborSerializable]` types and reads CIP-0057 blueprints now ships inside `Chrysalis.Codec`. Chrysalis 2.0 has no `Chrysalis.Codec.CodeGen` package. Remove the package reference; the reference to `Chrysalis.Codec` gives you the generator.

```xml
<!-- Before -->
<PackageReference Include="Chrysalis.Codec" Version="*-*" />
<PackageReference Include="Chrysalis.Codec.CodeGen" Version="*-*"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false" />

<!-- After -->
<PackageReference Include="Chrysalis.Codec" Version="*-*" />
```

An `<AdditionalFiles Include="plutus.json" />` item stays as it is.

## Blockfrost.GetScript

`Blockfrost.GetScript` is `Blockfrost.GetScriptAsync`, with the same parameters and result. The operation name in the messages of its `ProviderException` is now `GetScriptAsync`.

```csharp
// Before
Script script = await blockfrost.GetScript(scriptHash);

// After
Script script = await blockfrost.GetScriptAsync(scriptHash);
```

## Tip

`Tip.Slot` was the point at the tip of the chain. It is now `Tip.Point`, and `Tip.Slot` is the slot number of that point: a `ulong?`, `null` at origin.

```csharp
// Before
Point point = tip.Slot;
ulong? slot = tip.Slot is SpecificPoint specific ? specific.Slot : null;

// After
Point point = tip.Point;
ulong? slot = tip.Slot;
```

`new Tip(point, blockNumber)` and the CBOR form of a tip are unchanged. `Slot` is read-only, so `tip with { Slot = point }` becomes `tip with { Point = point }`, and a named argument `Slot:` becomes `Point:`.

## TransactionBuilder.Pparams

`TransactionBuilder.Pparams` is `TransactionBuilder.ProtocolParams`. It has the same type, `ProtocolParams?`. `TransactionBuilder.Create(ProtocolParams)`'s parameter `pparams` is now `protocolParams`, so a named argument `pparams:` becomes `protocolParams:`.

```csharp
// Before
TransactionBuilder builder = new() { Pparams = protocolParams };

// After
TransactionBuilder builder = new() { ProtocolParams = protocolParams };
```

## Other renames

| Before | After |
|---|---|
| `ShellyMaAuxiliaryData` | `ShelleyMaAuxiliaryData` |
| `TransactionExtension` | `TransactionExtensions` |
| `ByteArrayExtension` | `ByteArrayExtensions` |
| `MultiAssetExtension` | `MultiAssetExtensions` |
| `ScriptExtension` | `ScriptExtensions` |
| `LocalStateQueryExtension` | `LocalStateQueryExtensions` |
| `MetadataText` | `MetadatumText` |
| `SlotUtil.GetSlotFromUTCTime` | `SlotUtil.GetSlotFromUtcTime` |
| `SlotUtil.GetUTCTimeFromSlot` | `SlotUtil.GetUtcTimeFromSlot` |
| `DerivationType.HARD` | `DerivationType.Hard` |
| `DerivationType.SOFT` | `DerivationType.Soft` |

The five `*Extensions` classes keep their namespaces. Only code that names a class, such as a static call, `nameof`, `typeof` or a `cref`, changes; calling an extension method on a value, as in `transaction.Sign(key)`, does not. `MetadatumText` is the `TransactionMetadatum` case that holds text.

`DerivationType.HARD` and `DerivationType.SOFT` also change as text: `ToString()` gives `Hard` and `Soft`, and `Enum.Parse<DerivationType>("HARD")` throws unless it ignores case, so a stored `"HARD"` is read with `Enum.Parse<DerivationType>(text, ignoreCase: true)`.

## Providers take the network

`Koios`, `Kupmios` and `Ouroboros` no longer default to Preview. The network is an argument, as it already was for `UtxoRpc`.

```csharp
// Before
Koios koios = new();
Kupmios kupmios = new(kupoEndpoint, ogmiosEndpoint);
Ouroboros ouroboros = new("/ipc/node.socket");

// After
Koios koios = new(NetworkType.Preview);
Kupmios kupmios = new(kupoEndpoint, ogmiosEndpoint, NetworkType.Preview);
Ouroboros ouroboros = new("/ipc/node.socket", NetworkType.Preview);
```

`Ouroboros` also takes a magic, for a private network: `new Ouroboros(path, magic)`. The `NetworkType` form throws `ArgumentOutOfRangeException` for any network but `Mainnet`, `Preprod` and `Preview`. `new Ouroboros(path, 0)` is now ambiguous (CS0121): write `0UL` for a magic, or name the network.

## Blockfrost takes its URL

`Blockfrost` has no built-in host, and no default network. `url` is required, after the network; an empty `url`, which used to select the built-in host, throws `ArgumentException`, and `null` throws `ArgumentNullException`. A call that gave no `url` used `https://cardano-<network>.blockfrost.io/api/v0/`, with the lower-case name of the network.

```csharp
// Before
Blockfrost blockfrost = new(projectId, NetworkType.Preprod);

// After
Blockfrost blockfrost = new(projectId, NetworkType.Preprod, url);
```

`Koios` keeps its built-in hosts, and its `url` stays optional.

## AddCardanoProvider

`AddCardanoProvider` requires the key `NetworkType`, whatever the provider. A missing key was read as `Testnet`; now `AddCardanoProvider` throws `InvalidOperationException`, as it does for a value that is not a `NetworkType`, such as `"7"`. With the Blockfrost provider, the default, the key `BlockfrostUrl` is required as well: resolving the provider without it throws `InvalidOperationException`, as a missing `BlockfrostProjectId` does.

```jsonc
// Before
{ "BlockfrostProjectId": "YOUR_PROJECT_ID" }

// After
{ "NetworkType": "Preprod", "BlockfrostProjectId": "YOUR_PROJECT_ID", "BlockfrostUrl": "https://cardano-preprod.blockfrost.io/api/v0/" }
```

## Key bytes

`PublicKey.Key`, `PublicKey.Chaincode`, `PrivateKey.Key` and `PrivateKey.Chaincode` are `ReadOnlyMemory<byte>`; they were `byte[]`. The two `PublicKey` properties lose their setters: build a new `PublicKey` instead. The constructors `PublicKey(byte[], byte[])` and `PrivateKey(byte[], byte[])` copy the arrays they are given; they used to keep them, so a later write to the array changed the key and no longer does.

```csharp
// Before
byte[] bytes = privateKey.Key;
byte first = publicKey.Key[0];

// After
byte[] bytes = privateKey.Key.ToArray();
byte first = publicKey.Key.Span[0];
```

## Address bytes

`Address.ToBytes()` returns a copy, and `new Address(byte[])` copies the bytes it is given. For a Shelley address both used to share their array with the address, so a write to the array you passed in, or to the one `ToBytes()` returned, changed the address; it no longer does. Byron addresses were already copied.

## PublicKey.ToHex

`PublicKey.ToHex()` returns lower-case hex, as `Address.ToHex()` does; it returned upper case. A comparison or a lookup with upper-case text no longer matches: compare ignoring case, or call `ToUpperInvariant()` on the result.

## GetSlotNetworkConfigAsync

`GetSlotNetworkConfigAsync` can be called on a `Blockfrost`, `Koios` or `UtxoRpc` variable. It was only a default member of `ICardanoDataProvider`, so a call needed the interface type. The result is the same.

## Finding the call sites

Find affected callers with:

```sh
rg -n 'Chrysalis\.Wallet\.Models\.Enums|Ouroboros\.GetNetworkMagic|\.GetScript\(|\bPparams\b|ShellyMa|MetadataText|GetSlotFromUTCTime|GetUTCTimeFromSlot|DerivationType\.(HARD|SOFT)|\b(TransactionExtension|ByteArrayExtension|MultiAssetExtension|ScriptExtension|LocalStateQueryExtension)\b|\b(NodeClient|PeerClient)\.ConnectAsync\b|\b(Blockfrost|Koios|Kupmios|Ouroboros) \w+ = new\(|\bnew (Blockfrost|Koios|Kupmios|Ouroboros)\(|\bN2cV10AndAbove\(\)|\bN2nV11AndAbove\(\)' --type cs
rg -n 'Chrysalis\.Codec\.CodeGen' --glob '*.csproj'
rg -n 'BlockfrostProjectId|KupoUrl|OuroborosSocketPath'
```

For `Tip`, search for `\.Slot\b` and read each hit: code that used the value as a `Point` now reads `.Point`, and code that only prints or passes it on now gets the slot number.

For `ConnectAsync`, read each hit: a call without a network or a version table is an old call and becomes `OpenAsync`; a call with either is the new one.

For `PublicKey.ToHex`, search for `\.ToHex\(\)` and read each hit on a public key: the text is lower case now.

Each configuration the third search finds needs a `NetworkType`, and a `BlockfrostUrl` beside its `BlockfrostProjectId`.
