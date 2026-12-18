# A1-EDGES: names and packaging

Types moved to another namespace, one package is gone, and a set of names changed. Behaviour is the same under the new names. Almost every change below is a compile error until you apply it, so the build lists your call sites; the search at the end finds them first. The one that can compile and mean something else is `Tip.Slot`.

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

`TransactionBuilder.Pparams` is `TransactionBuilder.ProtocolParams`. It has the same type, `ProtocolParams?`. `TransactionBuilder.Create(ProtocolParams)` is unchanged.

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

Find affected callers with:

```sh
rg -n 'Chrysalis\.Wallet\.Models\.Enums|Ouroboros\.GetNetworkMagic|\.GetScript\(|\bPparams\b|ShellyMa|MetadataText|GetSlotFromUTCTime|GetUTCTimeFromSlot|DerivationType\.(HARD|SOFT)|\b(TransactionExtension|ByteArrayExtension|MultiAssetExtension|ScriptExtension|LocalStateQueryExtension)\b|\b(NodeClient|PeerClient)\.ConnectAsync\b' --type cs
rg -n 'Chrysalis\.Codec\.CodeGen' --glob '*.csproj'
```

For `Tip`, search for `\.Slot\b` and read each hit: code that used the value as a `Point` now reads `.Point`, and code that only prints or passes it on now gets the slot number.
