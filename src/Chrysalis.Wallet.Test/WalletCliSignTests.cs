using System.Globalization;
using System.Reflection;
using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Wallet.CIPs.CIP8.Builders;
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

            int exitCode = await RunSignAsync(directory, signingKey, address, output);

            Assert.Equal(0, exitCode);
            CoseSign1 signed = CoseSign1.FromCip8Format(await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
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

            int exitCode = await RunSignAsync(directory, DerivePaymentKey(0), address, output);

            Assert.Equal(1, exitCode);
            Assert.False(File.Exists(output));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Sign_OutputIsTheKeyFile_ExitsOneAndKeepsTheKey()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            PrivateKey signingKey = DerivePaymentKey(0);
            Address address = Address.FromPublicKeys(NetworkType.Preview, AddressType.EnterprisePayment, signingKey.GetPublicKey());
            string skeyPath = Path.Combine(directory, "payment.skey");

            int exitCode = await RunSignAsync(directory, signingKey, address, skeyPath);

            Assert.Equal(1, exitCode);
            Assert.Contains("cborHex", await File.ReadAllTextAsync(skeyPath, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("missing key file")]
    [InlineData("key file not JSON")]
    [InlineData("key file not a CBOR byte string")]
    [InlineData("detached, no payload")]
    public async Task Verify_BadInput_ExitsOneWithAnError(string caseName)
    {
        PrivateKey signingKey = DerivePaymentKey(0);
        CoseSign1Builder builder = new CoseSign1Builder().WithPayload("Hello Cardano!");
        CoseSign1 signed = (caseName == "detached, no payload" ? builder.WithDetachedPayload() : builder).Build(signingKey);
        string? vkeyText = caseName switch
        {
            "missing key file" => null,
            "key file not JSON" => "not json",
            "key file not a CBOR byte string" => /*lang=json,strict*/ """{"cborHex":"01"}""",
            _ => VerificationKeyFile(signingKey.GetPublicKey()),
        };

        (int exitCode, string output) = await RunVerifyAsync(signed, vkeyText);

        Assert.Equal(1, exitCode);
        Assert.Contains("Error: ", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AddressType.EnterprisePayment, 0, "belongs to")]
    [InlineData(AddressType.EnterprisePayment, 1, "does NOT belong to")]
    [InlineData(AddressType.Delegation, 0, "belongs to")]
    public async Task Verify_ValidSignature_ShowsTheAddressAndWhetherTheKeyOwnsIt(AddressType type, int addressKeyIndex, string ownership)
    {
        PrivateKey signingKey = DerivePaymentKey(0);
        Address address = Address.FromPublicKeys(NetworkType.Mainnet, type, DerivePaymentKey(addressKeyIndex).GetPublicKey());
        CoseSign1 signed = new CoseSign1Builder().WithPayload("Hello Cardano!").WithAddress(address).Build(signingKey);

        (int exitCode, string output) = await RunVerifyAsync(signed, VerificationKeyFile(signingKey.GetPublicKey()));

        Assert.Equal(0, exitCode);
        Assert.Contains($"Address: {address.ToBech32()} ({ownership} the --vkey key)", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "none in the protected headers")]
    [InlineData("A1676164647265737341FF", "not readable in the protected headers")]
    public async Task Verify_EmptyOrMalformedProtectedHeaders_ExitsZeroAndSaysSo(string protectedHex, string addressText)
    {
        PrivateKey signingKey = DerivePaymentKey(0);
        byte[] protectedHeaders = Convert.FromHexString(protectedHex);
        byte[] payload = "Hello Cardano!"u8.ToArray();
        CoseSign1 signed = new(protectedHeaders, CborMap.Create([]), payload, signingKey.Sign(new SigStructure(protectedHeaders, [], payload).ToCbor()));

        (int exitCode, string output) = await RunVerifyAsync(signed, VerificationKeyFile(signingKey.GetPublicKey()));

        Assert.Equal(0, exitCode);
        Assert.Contains($"Address: {addressText}", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Verify_ByronAddress_SaysOwnershipIsNotChecked()
    {
        // The Pallas Icarus vector of Addresses/ByronAddressTests.cs.
        const string byronAddress = "Ae2tdPwUPEZLs4HtbuNey7tK4hTKrwNwYtGqp7bDfCy2WdR3P6735W5Yfpe";
        PrivateKey signingKey = DerivePaymentKey(0);
        CoseSign1 signed = new CoseSign1Builder().WithPayload("Hello Cardano!").WithAddress(Address.FromBase58(byronAddress)).Build(signingKey);

        (int exitCode, string output) = await RunVerifyAsync(signed, VerificationKeyFile(signingKey.GetPublicKey()));

        Assert.Equal(0, exitCode);
        Assert.Contains($"Address: {byronAddress} (ownership not checked: a Byron address)", output, StringComparison.Ordinal);
    }

    private static PrivateKey DerivePaymentKey(int index) =>
        Mnemonic.Restore(CIP8Tests.CardanoSharpSeed, English.Words).GetRootKey().DeriveCardanoAccountKey().DerivePaymentKey(index);

    private static async Task<int> RunSignAsync(string directory, PrivateKey signingKey, Address address, string output)
    {
        string skeyPath = Path.Combine(directory, "payment.skey");
        string payloadPath = Path.Combine(directory, "message.txt");
        string cborHex = "5880" + Convert.ToHexString(signingKey.Key.Span) + Convert.ToHexString(signingKey.GetPublicKey().Key.Span) + Convert.ToHexString(signingKey.Chaincode.Span);
        await File.WriteAllTextAsync(skeyPath, $$"""{"type":"PaymentExtendedSigningKeyShelley_ed25519_bip32","cborHex":"{{cborHex}}"}""", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(payloadPath, "Hello Cardano!", TestContext.Current.CancellationToken);

        string[] args = ["sign", "--skey", skeyPath, "--address", address.ToBech32(), "--payload", payloadPath, "--output", output];
        return RunCli(args);
    }

    // The CLI's output is read from Console.Out, which this class alone redirects; its tests run one at a time.
    private static async Task<(int ExitCode, string Output)> RunVerifyAsync(CoseSign1 signed, string? vkeyText)
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        string vkeyPath = Path.Combine(directory, "payment.vkey");
        TextWriter console = Console.Out;
        using StringWriter output = new(CultureInfo.InvariantCulture);
        try
        {
            if (vkeyText is not null)
            {
                await File.WriteAllTextAsync(vkeyPath, vkeyText, TestContext.Current.CancellationToken);
            }

            Console.SetOut(output);
            return (RunCli(["verify", "--signature", signed.ToCip8Format(), "--vkey", vkeyPath]), output.ToString());
        }
        finally
        {
            Console.SetOut(console);
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string VerificationKeyFile(PublicKey key) =>
        $$"""{"type":"PaymentExtendedVerificationKeyShelley_ed25519_bip32","cborHex":"5840{{Convert.ToHexString(key.Key.Span)}}{{Convert.ToHexString(key.Chaincode.Span)}}"}""";

    private static int RunCli(string[] args)
    {
        MethodInfo entryPoint = typeof(Program).Assembly.EntryPoint!;
        return (int)entryPoint.Invoke(null, [args])!;
    }
}
