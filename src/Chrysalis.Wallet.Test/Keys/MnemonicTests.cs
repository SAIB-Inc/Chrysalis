using Chrysalis.Wallet.Models.Keys;
using Chrysalis.Wallet.Test.CIPs;
using Chrysalis.Wallet.Words;

namespace Chrysalis.Wallet.Test.Keys;

public class MnemonicTests
{
    [Theory]
    [InlineData(12)]
    [InlineData(15)]
    [InlineData(18)]
    [InlineData(21)]
    [InlineData(24)]
    public void Generate_ValidWordLength_ReturnsCorrectWordCount(int wordLength)
    {
        Mnemonic mnemonic = Mnemonic.Generate(English.Words, wordLength);
        Assert.Equal(wordLength, mnemonic.Words.Length);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(11)]
    [InlineData(25)]
    public void Generate_InvalidWordLength_ThrowsArgumentOutOfRangeException(int wordLength) => _ = Assert.Throws<ArgumentOutOfRangeException>(() => Mnemonic.Generate(English.Words, wordLength));

    [Fact]
    public void Generate_InvalidWordList_ThrowsArgumentOutOfRangeException()
    {
        string[] invalidWordList = new string[100];
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => Mnemonic.Generate(invalidWordList, 12));
    }

    [Fact]
    public void Restore_ValidMnemonic_RestoresCorrectly()
    {
        string phrase = TestVectors.Bip39ZeroEntropy12;

        Mnemonic mnemonic = Mnemonic.Restore(phrase, English.Words);

        Assert.Equal(12, mnemonic.Words.Length);
        Assert.Equal(phrase, string.Join(" ", mnemonic.Words));
    }

    [Fact]
    public void Restore_24WordMnemonic_RestoresCorrectly()
    {
        string phrase = CIP8Tests.CardanoSharpSeed;

        Mnemonic mnemonic = Mnemonic.Restore(phrase, English.Words);

        Assert.Equal(24, mnemonic.Words.Length);
        Assert.Equal(phrase, string.Join(" ", mnemonic.Words));
    }

    [Fact]
    public void Restore_RunsOfWhitespace_RestoresPhrase()
    {
        string phrase = TestVectors.Bip39ZeroEntropy12;

        Mnemonic mnemonic = Mnemonic.Restore(phrase.Replace(" ", "  ", StringComparison.Ordinal) + "\n");

        Assert.Equal(phrase, string.Join(" ", mnemonic.Words));
    }

    [Fact]
    public void Restore_InvalidWord_ThrowsArgumentException()
    {
        string invalidPhrase = "invalid word here abandon abandon abandon abandon abandon abandon abandon abandon about";

        _ = Assert.Throws<ArgumentException>(() => Mnemonic.Restore(invalidPhrase, English.Words));
    }

    [Fact]
    public void Restore_UnknownWord_ThrowsFormatException()
    {
        string invalidPhrase = "invalid word here abandon abandon abandon abandon abandon abandon abandon abandon about";

        _ = Assert.Throws<FormatException>(() => Mnemonic.Restore(invalidPhrase, English.Words));
    }

    [Fact]
    public void Restore_InvalidChecksum_ThrowsFormatException()
    {
        // BIP-39 zero-entropy test vector with the final word replaced by the first, invalidating the checksum.
        string invalidChecksum = "abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon abandon";

        _ = Assert.Throws<FormatException>(() => Mnemonic.Restore(invalidChecksum, English.Words));
    }

    [Fact]
    public void GetWords_ReturnsCorrectWords()
    {
        string phrase = TestVectors.Bip39ZeroEntropy12;
        Mnemonic mnemonic = Mnemonic.Restore(phrase, English.Words);

        string[] words = mnemonic.Words;

        Assert.Equal(12, words.Length);
        Assert.All(words.Take(11), w => Assert.Equal("abandon", w));
        Assert.Equal("about", words[11]);
    }

    [Fact]
    public void GetEntropy_ReturnsExpectedLength()
    {
        Mnemonic mnemonic = Mnemonic.Generate(English.Words, 12);

        Assert.Equal(16, mnemonic.Entropy.Length);
    }

    [Fact]
    public void GenerateAndRestore_RoundTrip_ProducesSameEntropy()
    {
        Mnemonic original = Mnemonic.Generate(English.Words, 24);
        string phrase = string.Join(" ", original.Words);
        byte[] originalEntropy = original.Entropy;

        Mnemonic restored = Mnemonic.Restore(phrase, English.Words);
        byte[] restoredEntropy = restored.Entropy;

        Assert.Equal(originalEntropy, restoredEntropy);
    }

    [Fact]
    public void Restore_9WordMnemonic_ThrowsFormatException() =>
        // 9-word mnemonics are non-standard and should be rejected
        _ = Assert.Throws<FormatException>(() =>
            Mnemonic.Restore("abandon abandon abandon abandon abandon abandon abandon abandon about", English.Words));

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(17)]
    [InlineData(31)]
    [InlineData(33)]
    public void CreateMnemonicFromEntropy_InvalidLength_ThrowsArgumentException(int length) =>
        _ = Assert.Throws<ArgumentException>("entropy", () => Mnemonic.CreateMnemonicFromEntropy(new byte[length], English.Words));

    [Theory]
    [InlineData(16, 12)]
    [InlineData(20, 15)]
    [InlineData(24, 18)]
    [InlineData(28, 21)]
    [InlineData(32, 24)]
    public void CreateMnemonicFromEntropy_AllowedLength_RestoresTheSameEntropy(int length, int wordCount)
    {
        byte[] entropy = [.. Enumerable.Range(0, length).Select(i => (byte)i)];

        Mnemonic mnemonic = Mnemonic.CreateMnemonicFromEntropy(entropy, English.Words);

        Assert.Equal(wordCount, mnemonic.Words.Length);
        Assert.Equal(entropy, Mnemonic.Restore(mnemonic.Words, English.Words).Entropy);
    }

    // L1-T7: the refusal says where the first bad word is, never what it says.
    [Fact]
    public void BadWord_ReportedByPosition_NeverByText()
    {
        string phrase = "abandon abandon qqqqqx abandon abandon abandon abandon abandon abandon abandon wwwwwy about";

        ArgumentException error = Assert.Throws<ArgumentException>(() => Mnemonic.Restore(phrase, English.Words));

        Assert.Contains("word 3 ", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("word 11", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("qqqqqx", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("wwwwwy", error.Message, StringComparison.Ordinal);
    }
}
