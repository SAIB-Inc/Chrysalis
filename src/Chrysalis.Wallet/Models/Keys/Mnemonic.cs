// Contains code adapted from CardanoSharp.Wallet (MIT), Copyright (c) 2021 CardanoSharp; changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Chrysalis.Wallet.Models.Keys;

/// <summary>
/// Represents a BIP-39 mnemonic phrase for generating deterministic wallets.
/// </summary>
public sealed class Mnemonic
{
    #region Properties

    /// <summary>
    /// Gets the mnemonic words.
    /// </summary>
    public IReadOnlyList<string> Words { get; }

    /// <summary>
    /// Gets the entropy bytes from which the mnemonic was derived.
    /// </summary>
    public ReadOnlyMemory<byte> Entropy { get; }

    #endregion

    #region Constants and Fields

    private static readonly int[] AllowedEntropyLengths = [16, 20, 24, 28, 32];
    private static readonly int[] AllowedWordLengths = [12, 15, 18, 21, 24];
    private const int AllWordsLength = 2048; // 1111 1111 111 -> 0..2047
    private const int BitsPerWord = 11;

    #endregion

    #region Constructors

    private Mnemonic(string[] words, byte[] entropy)
    {
        Words = words;
        Entropy = entropy;
    }

    #endregion

    #region Mnemonic Generation and Restoration

    /// <summary>
    /// Generates a new mnemonic from a given word list and word length.
    /// </summary>
    /// <param name="wordList">The BIP-39 word list containing 2048 words.</param>
    /// <param name="wordLength">The desired mnemonic length (12, 15, 18, 21, or 24).</param>
    /// <returns>A new Mnemonic instance.</returns>
    public static Mnemonic Generate(ImmutableArray<string> wordList, int wordLength = 24)
    {
        if (wordList.Length is not AllWordsLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(wordList),
                $"Expected {nameof(wordList)} length of {AllWordsLength}, but got {wordList.Length}."
            );
        }

        if (!AllowedWordLengths.Contains(wordLength))
        {
            throw new ArgumentOutOfRangeException(
                nameof(wordLength),
                $"Invalid {nameof(wordLength)}: {wordLength}. Must be one of ({string.Join(", ", AllowedWordLengths)})."
            );
        }

        int entropySize = AllowedEntropyLengths[Array.FindIndex(AllowedWordLengths, x => x == wordLength)];
        if (!AllowedEntropyLengths.Contains(entropySize))
        {
            throw new ArgumentOutOfRangeException(
                nameof(wordLength),
                $"Invalid derived entropy size: {entropySize}. Must be one of ({string.Join(", ", AllowedEntropyLengths)})."
            );
        }

        byte[] entropy = new byte[entropySize];
        using RandomNumberGenerator rng = RandomNumberGenerator.Create();
        rng.GetBytes(entropy);

        return CreateMnemonicFromEntropy(entropy, wordList);
    }

    /// <summary>
    /// Generates a new mnemonic using the English word list.
    /// </summary>
    /// <param name="wordLength">The desired mnemonic length (12, 15, 18, 21, or 24).</param>
    /// <returns>A new Mnemonic instance.</returns>
    public static Mnemonic Generate(int wordLength = 24) =>
        Generate(Wallet.Words.English.Words, wordLength);

    /// <summary>
    /// Restores a mnemonic from a space-separated string using the English word list.
    /// </summary>
    /// <param name="mnemonic">The space-separated mnemonic phrase.</param>
    /// <returns>A restored Mnemonic instance.</returns>
    public static Mnemonic Restore(string mnemonic) =>
        Restore(mnemonic, Wallet.Words.English.Words);

    /// <summary>
    /// Restores a mnemonic from an array of words using the English word list.
    /// </summary>
    /// <param name="mnemonicWords">The array of mnemonic words.</param>
    /// <returns>A restored Mnemonic instance.</returns>
    public static Mnemonic Restore(string[] mnemonicWords) =>
        Restore(mnemonicWords, Wallet.Words.English.Words);

    /// <summary>
    /// Restores a mnemonic from a space-separated string.
    /// </summary>
    /// <param name="mnemonic">The space-separated mnemonic phrase.</param>
    /// <param name="wordList">The BIP-39 word list containing 2048 words.</param>
    /// <returns>A restored Mnemonic instance.</returns>
    public static Mnemonic Restore(string mnemonic, ImmutableArray<string> wordList)
    {
        ArgumentNullException.ThrowIfNull(mnemonic);

        string[] wordArr = mnemonic.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return Restore(wordArr, wordList);
    }

    /// <summary>
    /// Restores a mnemonic from an array of words.
    /// </summary>
    /// <param name="mnemonicWords">The array of mnemonic words.</param>
    /// <param name="wordList">The BIP-39 word list containing 2048 words.</param>
    /// <returns>A restored Mnemonic instance.</returns>
    public static Mnemonic Restore(string[] mnemonicWords, ImmutableArray<string> wordList)
    {
        ArgumentNullException.ThrowIfNull(mnemonicWords);

        if (wordList.Length is not AllWordsLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(wordList),
                $"Expected {nameof(wordList)} length of {AllWordsLength}, but got {wordList.Length}."
            );
        }

        // Validate all mnemonic words exist in wordList; name the position of the first one that does not, never the word itself
        int unknown = Array.FindIndex(mnemonicWords, word => !wordList.Contains(word));
        if (unknown >= 0)
        {
            throw new FormatException($"Seed has invalid words: word {unknown + 1} is not in the word list.");
        }

        if (!AllowedWordLengths.Contains(mnemonicWords.Length))
        {
            throw new FormatException($"Invalid seed length. It must be one of the following values ({string.Join(", ", AllowedWordLengths)})");
        }

        int entropyBitLength = mnemonicWords.Length * BitsPerWord * 32 / 33;
        int entropyByteLength = entropyBitLength / 8;

        if (!AllowedEntropyLengths.Contains(entropyByteLength))
        {
            throw new ArgumentException($"Invalid entropy length derived from mnemonic: {entropyByteLength} bytes.", nameof(mnemonicWords));
        }

        byte[] entropy = new byte[entropyByteLength];

        int[] indices = [.. mnemonicWords.Select(word => wordList.IndexOf(word))];

        for (int i = 0; i < indices.Length; i++)
        {
            int wordIndex = indices[i];
            for (int j = 0; j < BitsPerWord; j++)
            {
                int bitPosition = (i * BitsPerWord) + j;
                if (bitPosition < entropyBitLength)
                {
                    bool bitValue = ((wordIndex >> (BitsPerWord - 1 - j)) & 1) == 1;
                    if (bitValue)
                    {
                        int byteIndex = bitPosition / 8;
                        int bitIndexInByte = 7 - (bitPosition % 8);
                        entropy[byteIndex] |= (byte)(1 << bitIndexInByte);
                    }
                }
            }
        }

        if (GetWordIndexFromBits(entropy, SHA256.HashData(entropy), (indices.Length - 1) * BitsPerWord) != indices[^1])
        {
            throw new FormatException("Invalid mnemonic checksum.");
        }

        return new Mnemonic(mnemonicWords, entropy);
    }

    /// <summary>
    /// Creates a mnemonic from entropy by calculating the checksum and mapping bits to words.
    /// </summary>
    /// <param name="entropy">The entropy bytes: 16, 20, 24, 28, or 32 of them (12, 15, 18, 21, or 24 words).</param>
    /// <param name="wordList">The BIP-39 word list.</param>
    /// <returns>A new Mnemonic instance derived from the given entropy.</returns>
    /// <exception cref="ArgumentException"><paramref name="entropy"/> is not 16, 20, 24, 28, or 32 bytes long.</exception>
    public static Mnemonic CreateMnemonicFromEntropy(byte[] entropy, ImmutableArray<string> wordList)
    {
        ArgumentNullException.ThrowIfNull(entropy);

        if (!AllowedEntropyLengths.Contains(entropy.Length))
        {
            throw new ArgumentException($"Entropy of {entropy.Length} bytes cannot be written as a mnemonic; pass 16, 20, 24, 28, or 32 bytes.", nameof(entropy));
        }

        int checksumBitLength = entropy.Length * 8 / 32;

        byte[] hash = SHA256.HashData(entropy);

        int totalBitLength = (entropy.Length * 8) + checksumBitLength;
        int wordCount = totalBitLength / BitsPerWord;

        string[] words = [.. Enumerable.Range(0, wordCount)
            .Select(i =>
            {
                int startBit = i * BitsPerWord;
                int index = GetWordIndexFromBits(entropy, hash, startBit);
                return wordList[index].Normalize(NormalizationForm.FormKD);
            })];

        return new(words, entropy);
    }

    /// <summary>
    /// Derives the root private key from a mnemonic phrase, applying Ed25519 scalar clamping to ensure key compliance.
    /// </summary>
    /// <param name="password">Optional password for additional key derivation security (default is empty string).</param>
    /// <returns>A PrivateKey instance with the derived and clamped root key.</returns>
    /// <remarks>
    /// The key follows CIP-3 Icarus: PBKDF2-HMAC-SHA512 of the password with the entropy as salt, 4096 rounds, 96 bytes (scalar, prefix, chain code).
    /// The scalar is clamped as BIP32-Ed25519 asks: the lowest 3 bits of byte 0 and the highest 3 bits of byte 31 are cleared, and the second-highest bit of byte 31 is set.
    /// </remarks>
    public PrivateKey GetRootKey(string password = "")
    {
        ArgumentNullException.ThrowIfNull(password);

        byte[] rootKey = Rfc2898DeriveBytes.Pbkdf2(password, Entropy.Span, 4096, HashAlgorithmName.SHA512, 96);
        rootKey[0] &= 0b1111_1000;
        rootKey[31] &= 0b0001_1111;
        rootKey[31] |= 0b0100_0000;

        return new PrivateKey(rootKey.AsMemory(0, 64), rootKey[64..]);
    }

    #endregion

    #region Bit Utilities

    /// <summary>
    /// Extracts 11 bits (BIP39 standard) from the combined entropy and checksum,
    /// and returns them as an integer index for the word list.
    /// </summary>
    private static int GetWordIndexFromBits(byte[] entropy, byte[] hash, int startBit)
    {
        int entropyBitLength = entropy.Length * 8;

        return Enumerable.Range(0, BitsPerWord)
            .Sum(bitOffset =>
            {
                int position = startBit + bitOffset;
                bool bitValue = position < entropyBitLength
                    ? GetBitFromByteArray(entropy, position)
                    : GetBitFromByteArray(hash, position - entropyBitLength);

                return bitValue ? 1 << (BitsPerWord - 1 - bitOffset) : 0;
            });
    }

    /// <summary>
    /// Extracts a single bit from a byte array at the specified bit position.
    /// </summary>
    private static bool GetBitFromByteArray(byte[] data, int bitPosition)
    {
        int byteIndex = bitPosition / 8;
        int bitIndex = 7 - (bitPosition % 8); // MSB first
        return ((data[byteIndex] >> bitIndex) & 1) == 1;
    }

    #endregion
}
