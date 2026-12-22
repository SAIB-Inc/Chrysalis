# Byron block, header and transaction members as their real arrays and maps

## Summary

Eleven members of the Byron types in `Chrysalis.Codec.Types.Cardano.Core.Byron` were declared as
`CborEncodedValue` (tag-24 bytes) where the Byron schema has an array or a map, so reading one
from a real block threw `CborDecodeException`. Each is now the typed value the chain holds, and
a value rebuilt from the parts that were read writes the bytes the chain has.

## Which members changed

| Member | After |
|---|---|
| `ByronTx.Attributes`, `ByronBlockExtraData.Attributes` | `ByronAttributes`: the map's entries in wire order |
| `ByronMainBlock.Extra`, `ByronEbBlock.Extra`, `ByronEbbHead.ExtraData` | `ByronExtraAttributes`: the one-item list `[attributes]` |
| `ByronEbBlock.Body` | `CborList<Hash28>`: the stakeholder ids |
| `ByronBlockProof.SscProof` | `ByronSscProof`: one of four cases |
| `ByronBlockSig.Data` | `ByronSignatureData`: a signature, or a delegation certificate with the delegate's signature |
| `ByronBlockBody.SscPayload` | `ByronSscPayload`: one of four cases |
| `ByronBlockBody.DlgPayload` | `CborList<ByronDlg>` |
| `ByronBlockBody.UpdPayload` | `ByronUpdatePayload`: no proposal or one, and the votes |

Every one was a `CborEncodedValue`. The `Create` of each owning type takes the new type in the
same position. Not changed: `ByronTxIn.Data`, `ByronTxWitness.Data` and `ByronAddress.Payload`,
which the schema does give as tag-24 bytes.

## Before / after

```csharp
// Before: each of these getters threw on a real block.
// After:
foreach (ByronUpdateProposal proposal in block.Body.UpdPayload.Proposal)               // none or one
{
    foreach (PlutusBigInt slotDuration in proposal.BlockVersionModifier.SlotDuration)  // none (unchanged) or one
    {
    }
}

switch (block.Body.SscPayload.Value)
{
    case ByronSscCommitmentsPayload commitments: break;
    case ByronSscOpeningsPayload openings: break;
    case ByronSscSharesPayload shares: break;
    case ByronSscCertificatesPayload certificates: break;
}

switch (block.Header.ConsensusData.Signature.Data.Value)
{
    case CborBytes signature: break;                                                         // variant 0
    case ByronDelegatedSignature { Delegation.Value: ByronLightDlg } lightDelegated: break;  // variant 1
    case ByronDelegatedSignature { Delegation.Value: ByronDlg } delegated: break;            // variant 2
}
```

| Before | After |
|---|---|
| `tx.Attributes.Value` (threw on a real transaction) | `tx.Attributes.Raw` for the map's bytes; `foreach ((CborAny key, CborAny value) in tx.Attributes.Value)` for its entries |
| `ByronTx.Create(inputs, outputs, new CborEncodedValue(map))` | `ByronTx.Create(inputs, outputs, ByronAttributes.Create([]))`, or `ByronAttributes.Read(map)` for bytes you hold |
| `ByronMainBlock.Create(header, body, new CborEncodedValue(extra))` | `ByronMainBlock.Create(header, body, ByronExtraAttributes.Create(ByronAttributes.Create([])))` |
| `ByronBlockSig.Create(0, new CborEncodedValue(signature))` | `ByronBlockSig.Create(0, new ByronSignatureData(CborBytes.Create(signature)))` |
| `ByronBlockSig.Create(2, new CborEncodedValue(bytes))` | `ByronBlockSig.Create(2, new ByronSignatureData(ByronDelegatedSignature.Create(new ByronSignatureDelegation(dlg), signature)))`, `dlg` a `ByronDlg` |

Search patterns: `\.(Attributes|Extra|ExtraData|SscProof|SscPayload|DlgPayload|UpdPayload)\.Value\b`,
`(ByronTx|ByronBlockExtraData|ByronBlockProof|ByronBlockSig|ByronBlockBody|ByronMainBlock|ByronEbBlock|ByronEbbHead)\.Create\b`;
and, since their names are common ones, `\.Data\.Value\b` where the value is
a `ByronBlockSig` and `\.Body\.Value\b` where it is a `ByronEbBlock`.

## Behaviour changes

- The eleven getters return a value for a real Byron block. Before, they threw.
- A typed value is its parts, not a copy of bytes. For bytes you hold, the type's `Read` gives
  the typed value; `.Raw` gives the bytes of a value that was read. Nothing converts a
  `CborEncodedValue` into one of the new types.
- `ByronBlockSig` checks that `Variant` and `Data` agree (0: a signature, 1: a light delegation,
  2: a delegation) when it is read and when it is built. Another pairing throws
  `CborValidationException`.
- Each case of `ByronSscProof` and `ByronSscPayload` holds its own leading number, `Variant`
  (0 to 3). A union whose case holds another number is refused when it is written.
- The chain holds the secret-sharing commitments and certificates as sets, under tag 258. A list
  built with `CborList.Create` is definite and untagged, so build these two with
  `CborList.Create(items, hasSetTag: true)`.
- `ByronAttributes` keeps every entry in wire order, a repeated key and a null key or value
  included. A value that was read keeps its bytes; a list built by hand is written as a definite
  map unless it is marked with `IndefiniteStateTracker.SetIndefinite`.
- Three shapes follow the node's own Byron decoder where the text of the Byron schema differs.
  The source is cardano-ledger at commit `30a3e666b84f9d056f464b3a00c56ab0c5bccacd` (tag
  `cardano-ledger-byron-1.3.0.0`), under `eras/byron/ledger/impl/src/Cardano/Chain/`:
  - A VSS certificate is `[vssKey, expiryEpoch, signature, signingKey]` (`Ssc.hs:243-253`).
  - The decrypted shares of one stakeholder are a map, `ByronShareMap` (`Ssc.hs:230-234`). The
    node never decodes the pair form the schema text gives, and it is not read here.
  - `SlotDuration`, `MaxBlockSize`, `MaxHeaderSize`, `MaxTxSize` and `MaxProposalSize` of
    `ByronBlockVersionModifier` are `PlutusBigInt`, the codec's integer of any size: the node
    decodes each as a natural number with no upper bound
    (`Update/ProtocolParametersUpdate.hs:37-41`, `:136-152`). A value below 2^64 is a
    `PlutusUint64`; a larger one is a `PlutusBigUint`, whose `Value` is its big-endian bytes. The
    type's other numbers are `ulong`: the node holds each in 64 bits or fewer (`:36`, `:42-46`,
    `:49`).
- These readers are as lenient as the rest of the library, so in two places they read what the
  node refuses (same commit, `libs/cardano-ledger-binary/src/Cardano/Ledger/Binary/Decoding/`).
  The node accepts only a definite-length share map (`Drop.hs:40-43`); an indefinite one is read
  here. The node refuses a negative value in the five numbers above (`Decoder.hs:1337-1342`);
  `PlutusBigInt` can hold one, and it is read here.
- `Block.Read`, the reader that is given no era, now also requires the `[attributes]` items and
  the update payload of a Byron block to be lists of the right length. `BlockWithEra.Read` is
  unchanged.
