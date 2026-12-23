using Chrysalis.Wallet.Models.Keys;
using Chrysalis.Wallet.Words;

namespace Chrysalis.Wallet.Test.Keys;

public class PublicKeyVerifyTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(63)]
    [InlineData(65)]
    [InlineData(128)]
    public void Verify_SignatureNot64Bytes_ReturnsFalse(int signatureLength)
    {
        PrivateKey privateKey = Mnemonic.Restore(TestVectors.Bip39ZeroEntropy12, English.Words).GetRootKey();
        PublicKey publicKey = privateKey.GetPublicKey();
        byte[] message = "Hello, Cardano!"u8.ToArray();
        byte[] signature = privateKey.Sign(message);
        byte[] resized = new byte[signatureLength];
        signature.AsSpan(0, Math.Min(signatureLength, signature.Length)).CopyTo(resized);

        Assert.True(publicKey.Verify(message, signature));
        Assert.False(publicKey.Verify(message, resized));
    }
}
