using System.Reflection;
using Chrysalis.Codec;
using Chrysalis.Wallet.CIPs.CIP8.Extensions;
using Chrysalis.Wallet.CIPs.CIP8.Models;
using Chrysalis.Wallet.Models.Addresses;
using Chrysalis.Wallet.Models.Enums;
using Chrysalis.Wallet.Models.Keys;
using Chrysalis.Wallet.Test.CIPs;
using Chrysalis.Wallet.Words;

namespace Chrysalis.Wallet.Test;

public class WalletCliSignTests
{
    [Fact]
    public async Task Sign_BindsTheGivenPreviewAddress()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            PrivateKey signingKey = DerivePaymentKey(0);
            Address address = Address.FromPublicKeys(NetworkType.Preview, AddressType.EnterprisePayment, signingKey.GetPublicKey());
            string output = Path.Combine(directory, "signature.txt");

            int exitCode = await RunSignAsync(directory, signingKey, null, address, output);

            Assert.Equal(0, exitCode);
            CoseSign1 signed = CoseMessageExtensions.FromCip8Format(await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
            Assert.Equal("a201276761646472657373581d" + address.ToHex(), Convert.ToHexStringLower(signed.ProtectedHeaders));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Sign_AddressOfAnotherKey_ExitsOneAndWritesNothing()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            PublicKey otherKey = DerivePaymentKey(1).GetPublicKey();
            Address address = Address.FromPublicKeys(NetworkType.Mainnet, AddressType.EnterprisePayment, otherKey);
            string output = Path.Combine(directory, "signature.txt");

            int exitCode = await RunSignAsync(directory, DerivePaymentKey(0), otherKey, address, output);

            Assert.Equal(1, exitCode);
            Assert.False(File.Exists(output));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static PrivateKey DerivePaymentKey(int index) =>
        Mnemonic.Restore(CIP8Tests.CardanoSharpSeed, English.Words).GetRootKey().DeriveCardanoAccountKey().DerivePaymentKey(index);

    private static async Task<int> RunSignAsync(string directory, PrivateKey signingKey, PublicKey? verificationKey, Address address, string output)
    {
        string skeyPath = Path.Combine(directory, "payment.skey");
        string vkeyPath = Path.Combine(directory, "payment.vkey");
        string payloadPath = Path.Combine(directory, "message.txt");
        string cborHex = "5880" + Convert.ToHexString(signingKey.Key.Span) + Convert.ToHexString(signingKey.GetPublicKey().Key.Span) + Convert.ToHexString(signingKey.Chaincode.Span);
        await File.WriteAllTextAsync(skeyPath, $$"""{"type":"PaymentExtendedSigningKeyShelley_ed25519_bip32","cborHex":"{{cborHex}}"}""", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(payloadPath, "Hello Cardano!", TestContext.Current.CancellationToken);

        string[] vkeyArgs = [];
        if (verificationKey is not null)
        {
            await File.WriteAllTextAsync(vkeyPath, $$"""{"type":"PaymentVerificationKeyShelley_ed25519","cborHex":"5820{{Convert.ToHexString(verificationKey.Key.Span)}}"}""", TestContext.Current.CancellationToken);
            vkeyArgs = ["--vkey", vkeyPath];
        }

        string[] args = ["sign", "--skey", skeyPath, "--address", address.ToBech32(), "--payload", payloadPath, "--output", output, .. vkeyArgs];
        MethodInfo entryPoint = typeof(Program).Assembly.EntryPoint!;
        return (int)entryPoint.Invoke(null, [args])!;
    }
}
