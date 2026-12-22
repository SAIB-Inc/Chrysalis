# BLS-1: five unused public members of Bls12381 are removed

`Bls12381.G1Compress`, `G1Uncompress`, `G2Compress`, `G2Uncompress` and the constant `Fp12Size` are removed. Nothing in this repository called them, and no other public member or signature changes.

## What to use instead

- Every remaining `Bls12381` member that takes or returns a point uses the compressed form: 48 bytes for G1 (`G1CompressedSize`) and 96 bytes for G2 (`G2CompressedSize`). `G1Add`, `G1Neg`, `G1ScalarMul`, `G1Equal`, `MillerLoop` and the G2 twins read that form; `G1Add`, `G1Neg`, `G1ScalarMul`, `G1HashToGroup` and the G2 twins write it.
- `G1Compress` and `G2Compress` re-encoded the compressed point they were given, so a caller keeps the point it has.
- `G1Uncompress` and `G2Uncompress` returned the point's x and y as 96 bytes (G1) or 192 bytes (G2); no other `Bls12381` member accepts that form (see CR-1).
- `Fp12Size` was 576, the length of a `MillerLoop` result; that length is unchanged.
