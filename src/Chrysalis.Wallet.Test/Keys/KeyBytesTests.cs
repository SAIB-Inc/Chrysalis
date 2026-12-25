using Chrysalis.Wallet.Models.Addresses;
using Chrysalis.Wallet.Models.Keys;
using Chrysalis.Wallet.Test.Addresses;
using Chrysalis.Wallet.Words;

namespace Chrysalis.Wallet.Test.Keys;

public class KeyBytesTests
{
    [Fact]
    public void PrivateKey_ChangingSourceArrays_ChangesNeitherKeyNorChaincode()
    {
        byte[] seed = new byte[32];
        seed[0] = 1;
        byte[] chain = new byte[32];
        byte[] expected = [.. seed];
        byte[] expectedChain = [.. chain];

        PrivateKey key = new(seed, chain);
        ReadOnlyMemory<byte> held = key.Key;
        ReadOnlyMemory<byte> heldChain = key.Chaincode;
        seed[0] = 2;
        chain[0] = 2;

        Assert.True(held.Span.SequenceEqual(expected));
        Assert.True(heldChain.Span.SequenceEqual(expectedChain));
    }

    [Fact]
    public void PrivateKey_HashCode_TakesNothingOfTheKey()
    {
        byte[] seed = new byte[32];
        seed[0] = 1;

        Assert.Equal(new PrivateKey(new byte[32], new byte[32]).GetHashCode(), new PrivateKey(seed, new byte[32]).GetHashCode());
    }

    [Fact]
    public void PublicKey_ChangingSourceArrays_ChangesNeitherKeyNorChaincode()
    {
        byte[] seed = new byte[32];
        seed[0] = 1;
        byte[] chain = new byte[32];
        byte[] expected = [.. seed];
        byte[] expectedChain = [.. chain];

        PublicKey key = new(seed, chain);
        ReadOnlyMemory<byte> held = key.Key;
        ReadOnlyMemory<byte> heldChain = key.Chaincode;
        seed[0] = 2;
        chain[0] = 2;

        Assert.True(held.Span.SequenceEqual(expected));
        Assert.True(heldChain.Span.SequenceEqual(expectedChain));
    }

    [Fact]
    public void Address_ChangingToBytesResult_DoesNotChangeAddress()
    {
        Address address = Address.FromBech32(AddressTests.ExpectedMainnetBase);

        byte[] given = address.ToBytes();
        given[^1] ^= 0xFF;

        Assert.Equal(AddressTests.ExpectedMainnetBase, address.ToBech32());
    }

    [Fact]
    public void Address_ChangingConstructorArray_DoesNotChangeAddress()
    {
        byte[] raw = [.. Address.FromBech32(AddressTests.ExpectedMainnetBase).ToBytes()];

        Address address = new(raw);
        raw[^1] ^= 0xFF;

        Assert.Equal(AddressTests.ExpectedMainnetBase, address.ToBech32());
    }

    [Fact]
    public void Mnemonic_WipingEntropyArray_KeepsTheKeysOfItsWords()
    {
        byte[] entropy = new byte[32];
        entropy[0] = 1;

        Mnemonic mnemonic = Mnemonic.CreateMnemonicFromEntropy(entropy, English.Words);
        Array.Clear(entropy);

        Assert.True(mnemonic.GetRootKey().Key.Span.SequenceEqual(Mnemonic.Restore(string.Join(" ", mnemonic.Words)).GetRootKey().Key.Span));
    }

    [Fact]
    public void Mnemonic_ChangingWordsArray_DoesNotChangeWords()
    {
        string phrase = string.Join(" ", Mnemonic.CreateMnemonicFromEntropy(new byte[16], English.Words).Words);
        string[] words = phrase.Split(' ');

        Mnemonic mnemonic = Mnemonic.Restore(words);
        words[0] = "zoo";

        Assert.Equal(phrase, string.Join(" ", mnemonic.Words));
    }
}
