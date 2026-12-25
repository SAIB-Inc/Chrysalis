; Unshipped diagnostic rules

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
CHCB001 | Chrysalis.Codec | Warning | Unknown wire discriminator
CHCB002 | Chrysalis.Codec | Info | Overlapping wire shapes
CHCB003 | Chrysalis.Codec | Error | Invalid declared union reader signature
CHCB004 | Chrysalis.Codec | Warning | Plutus data bytes written in one piece
CHCB005 | Chrysalis.Codec | Error | Invalid official union declaration
CHCB006 | Chrysalis.Codec | Error | Invalid official union case list
CHCB007 | Chrysalis.Codec | Error | Invalid official union case type
CHCB008 | Chrysalis.Codec | Error | Invalid hash type declaration
CHCB009 | Chrysalis.Codec | Error | Invalid lazy union
CHCB010 | Chrysalis.Codec | Error | Closed CBOR union discovery failed
CHCB011 | Chrysalis.Codec | Error | Out-of-order [CborOrder] fields
CHCB012 | Chrysalis.Codec | Error | Constructor field that can be null
CHCB013 | Chrysalis.Codec | Error | Constructor field that Plutus data cannot hold
CHCB014 | Chrysalis.Codec | Error | Constructor without an index whose fields are not one list
CHCB015 | Chrysalis.Codec | Error | Validator of another construction of a generic type
CHCB016 | Chrysalis.Codec | Error | Second validator of one type
CHCB017 | Chrysalis.Codec | Error | First member that cannot hold the [CborIndex]
CHCB018 | Chrysalis.Codec | Error | Constructor parameter that no member answers
CHCB019 | Chrysalis.Codec | Warning | Settable member the generator leaves out
CHCB020 | Chrysalis.Codec | Error | [CborDefinite] size that is not the member count
CHCB021 | Chrysalis.Codec | Error | Map member without a key of the map's kind
CHCB022 | Chrysalis.Codec | Error | Type of several members without a shape attribute
CHCB023 | Chrysalis.Codec | Error | Record struct with a parameter list
CHCB024 | Chrysalis.Codec | Error | Two members with one [CborProperty] key
CHCB026 | Chrysalis.Codec | Error | [CborUnionHint] declared before its discriminant member
CHCB027 | Chrysalis.Codec | Error | Member without [CborOrder] in a type of several parts
CHCB028 | Chrysalis.Codec | Error | Type that writes none of its settable properties
CHCB029 | Chrysalis.Codec | Error | [CborTag] on a union
CHCB030 | Chrysalis.Codec | Error | Second shape attribute on one type
CHCB031 | Chrysalis.Codec | Error | Two members with one [CborOrder] number in a type of several parts
