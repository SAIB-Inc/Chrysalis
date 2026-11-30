# C0b: `DatumHash()` of a map output

`DatumHash()` now returns null, not an empty hash, for a map-form output without a datum hash (no datum, or an inline datum). Test `is not null` or `.HasValue` instead of `IsEmpty`.
