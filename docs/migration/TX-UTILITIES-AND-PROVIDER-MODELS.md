# Tx utilities and provider response models

Small helpers left `Chrysalis.Tx`, and the provider response models are no longer public. Each line says what to write instead.

## Removed or renamed

- `HexStringCache` is removed (`FromHexString`, `ToHexString`, `ClearCache`, `CacheStats`): write `Convert.FromHexString(hex)` and `Convert.ToHexString(bytes)`. There is no cache, so each call returns a new array, and a null argument throws `ArgumentNullException` where the helpers returned an empty array or string. `Blockfrost.CacheStats` is removed with it.
- `CborListExtensions.ToCborSet(list)` is removed: write `CborList.Create(list, hasSetTag: true)`. `CborTypeDefaults` (`TransactionBody`, `TransactionWitnessSet`, `AuxiliaryData`) and `ByteArrayEqualityComparer` are removed with no replacement: each default was `default` of its type, and a comparer of byte arrays is your own `IEqualityComparer<byte[]>`.
- `SlotUtil.GetSlotNetworkConfig(networkType)` is removed: write `SlotNetworkConfig.FromNetworkType(networkType)`. `SlotUtil.GetSlotFromUnixTime(config, seconds)` is removed: write `SlotUtil.GetSlotFromUtcTime(config, DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime)`; seconds outside the range of `DateTimeOffset` still throw `ArgumentOutOfRangeException`.
- `MultiAssetExtensions.PolicyId(multiAsset)` is renamed `PolicyIds` (it returns every policy id of the value). `Chrysalis.Tx.Models.RationalNumber` is removed: write `CborRationalNumber`.

## Provider response models are internal

- `BlockfrostUtxo`, `Amount`, `BlockfrostProtocolParametersResponse` and `BlockfrostMetadataResponse` (Blockfrost), and `KupoValue`, `KupoScript` and `KupoMatch` (Kupmios), are internal to the providers in this repository. Read a provider's answer through its `ICardanoDataProvider` methods; a stub answers with the JSON the service sends, not with these types. `KupoCreatedAt` and `KupoSpentAt` are removed.

## Behaviour

- `Blockfrost.GetUtxoByOutRefAsync` returns null for any output whose answer carries `consumed_by_tx`. Before, a value that was not 64 hexadecimal digits threw a non-transient `ProviderException`.
