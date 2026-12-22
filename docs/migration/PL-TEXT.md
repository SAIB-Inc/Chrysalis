# UPLC text is read as plutus reads it

- `UplcParser` now reads text plutus reads and it refused before: nested `{- -}` comments, `( )`, `- 5`, a negative `Constr` tag, backtick-quoted names, and form feed, vertical tab and Unicode spaces as white space. A name of any length is one token, and deep text parses to about 700,000 levels from any calling thread.
- It now refuses, always with `ParseException`: `\u` and unknown escapes such as `\q`, an escape value over U+10FFFF, a `bls12_381_mlresult` literal, a version part over 2147483647, and a name that starts with `-` or `+`, such as `(lam -x -x)`.
- String escapes are read as Haskell reads them: `\x`, `\o` and decimal escapes read all their digits, `\'`, `\^A`, `\&` and `\SOH` work, and a surrogate value gives U+FFFD. Before, `"X\xD800Z"` read as X, U+00D8, 0, 0, Z; now it reads as X, U+FFFD, Z.
