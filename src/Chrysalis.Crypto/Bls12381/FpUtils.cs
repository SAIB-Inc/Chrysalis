// Contains code adapted from noble-curves (MIT), Copyright (c) 2022 Paul Miller (https://paulmillr.com); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using System.Numerics;

namespace Chrysalis.Crypto.Bls12381;

/// <summary>
/// Shared utilities for field arithmetic.
/// </summary>
internal static class FpUtils
{
    /// <summary>
    /// Always-positive modular reduction.
    /// C# BigInteger % can return negative for negative dividends.
    /// </summary>
    internal static BigInteger PosMod(BigInteger a, BigInteger b)
    {
        BigInteger r = a % b;
        return r >= 0 ? r : r + b;
    }

    /// <summary>
    /// Convert BigInteger to big-endian byte array of specified length.
    /// </summary>
    internal static byte[] NumberToBytesBE(BigInteger n, int length)
    {
        byte[] bytes = n.ToByteArray(isUnsigned: true, isBigEndian: true);
        if (bytes.Length == length)
        {
            return bytes;
        }

        if (bytes.Length > length)
        {
            return bytes[^length..];
        }

        byte[] padded = new byte[length];
        bytes.CopyTo(padded.AsSpan(length - bytes.Length));
        return padded;
    }

    /// <summary>
    /// Convert big-endian bytes to BigInteger (unsigned).
    /// </summary>
    internal static BigInteger BytesToNumberBE(ReadOnlySpan<byte> bytes) => new(bytes, isUnsigned: true, isBigEndian: true);

    /// <summary>
    /// Bit length of a BigInteger.
    /// </summary>
    internal static int BitLen(BigInteger n) => n <= 0 ? 0 : (int)n.GetBitLength();

    /// <summary>
    /// Get bit at position i (0 = LSB).
    /// </summary>
    internal static bool BitGet(BigInteger n, int i) => ((n >> i) & 1) == 1;
}
