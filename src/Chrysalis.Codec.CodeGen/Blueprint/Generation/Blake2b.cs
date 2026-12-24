using System.Globalization;

namespace Chrysalis.Codec.CodeGen.Blueprint.Generation;

/// <summary>Blake2b (RFC 7693) without a key, enough to hash a Plutus script as the ledger and Chrysalis.Tx's HashHex do.</summary>
internal static class Blake2b
{
    private static readonly ulong[] Iv =
    [
        0x6A09E667F3BCC908, 0xBB67AE8584CAA73B, 0x3C6EF372FE94F82B, 0xA54FF53A5F1D36F1,
        0x510E527FADE682D1, 0x9B05688C2B3E6C1F, 0x1F83D9ABFB41BD6B, 0x5BE0CD19137E2179,
    ];

    // The message words each round reads, two per mix, for rounds 0 to 9, two rounds to a line; rounds 10 and 11 repeat rounds 0 and 1.
    private static readonly byte[] Sigma =
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3,
        11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4, 7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8,
        9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13, 2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9,
        12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11, 13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10,
        6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5, 10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0,
    ];

    // The four state words of each mix of a round: the four columns, then the four diagonals.
    private static readonly byte[] Lanes = [0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15, 0, 5, 10, 15, 1, 6, 11, 12, 2, 7, 8, 13, 3, 4, 9, 14];

    /// <summary>Whether the text is whole bytes of hex digits; the empty text is.</summary>
    public static bool IsHex(string text) => text.Length % 2 == 0 && text.All(Uri.IsHexDigit);

    /// <summary>The 56 lowercase hex digits of the 28-byte hash of the language byte and the script's bytes, or null when the code is not whole bytes of hex.</summary>
    public static string? ScriptHash(byte language, string compiledCode)
    {
        if (!IsHex(compiledCode))
        {
            return null;
        }

        byte[] data = [language, .. Bytes(compiledCode)];
        ulong[] h = [.. Iv];
        h[0] ^= 0x0101001C; // a 28-byte digest, no key, fanout and depth 1
        for (int offset = 0; offset < data.Length; offset += 128)
        {
            Compress(h, data, offset, Math.Min(128, data.Length - offset), last: data.Length - offset <= 128);
        }

        return string.Concat(Enumerable.Range(0, 28).Select(i => ((byte)(h[i / 8] >> (8 * (i % 8)))).ToString("x2", CultureInfo.InvariantCulture)));
    }

    /// <summary>The bytes the hex text gives, which must be whole bytes of hex.</summary>
    public static byte[] Bytes(string hex) => [.. Enumerable.Range(0, hex.Length / 2).Select(i => byte.Parse(hex.Substring(2 * i, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture))];

    private static void Compress(ulong[] h, byte[] data, int offset, int length, bool last)
    {
        ulong[] m = new ulong[16];
        for (int i = 0; i < length; i++)
        {
            m[i / 8] |= (ulong)data[offset + i] << (8 * (i % 8));
        }

        ulong[] v = [.. h, .. Iv];
        v[12] ^= (ulong)(offset + length);
        v[14] ^= last ? ulong.MaxValue : 0;
        for (int round = 0; round < 12; round++)
        {
            for (int lane = 0; lane < 32; lane += 4)
            {
                int a = Lanes[lane], b = Lanes[lane + 1], c = Lanes[lane + 2], d = Lanes[lane + 3], word = (round % 10 * 16) + (lane / 2);
                v[a] += v[b] + m[Sigma[word]];
                v[d] = RotateRight(v[d] ^ v[a], 32);
                v[c] += v[d];
                v[b] = RotateRight(v[b] ^ v[c], 24);
                v[a] += v[b] + m[Sigma[word + 1]];
                v[d] = RotateRight(v[d] ^ v[a], 16);
                v[c] += v[d];
                v[b] = RotateRight(v[b] ^ v[c], 63);
            }
        }

        for (int i = 0; i < 8; i++)
        {
            h[i] ^= v[i] ^ v[i + 8];
        }
    }

    private static ulong RotateRight(ulong value, int count) => (value >> count) | (value << (64 - count));
}
