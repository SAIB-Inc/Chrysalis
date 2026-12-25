using System.Text;
using System.Text.Json;
using Chrysalis.Codec.Types;
using Chrysalis.Wallet.Cli;
using Chrysalis.Wallet.CIPs.CIP8.Builders;
using Chrysalis.Wallet.CIPs.CIP8.Extensions;
using Chrysalis.Wallet.CIPs.CIP8.Models;
using Chrysalis.Wallet.CIPs.CIP8.Signers;
using Chrysalis.Wallet.Models.Addresses;
using Chrysalis.Wallet.Models.Enums;
using Chrysalis.Wallet.Models.Keys;

if (args.Length == 0)
{
    ShowHelp();
    return 0;
}

try
{
    switch (args[0].ToUpperInvariant())
    {
        case "SIGN":
            return await HandleSign([.. args.Skip(1)]).ConfigureAwait(false);
        case "VERIFY":
            return await HandleVerify([.. args.Skip(1)]).ConfigureAwait(false);
        case "HELP":
        case "--HELP":
        case "-H":
            ShowHelp();
            return 0;
        default:
            Console.WriteLine($"Unknown command: {args[0]}");
            ShowHelp();
            return 1;
    }
}
catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentException or IOException or UnauthorizedAccessException or JsonException or SAIB.Cbor.CborException)
{
    Console.WriteLine($"Error: {ex.Message}");
    return 1;
}

static void ShowHelp()
{
    Console.WriteLine("Chrysalis Wallet CLI - Sign and verify messages using CIP-8");
    Console.WriteLine();
    Console.WriteLine("Usage:");
    Console.WriteLine("  dotnet run sign --skey <file> --address <bech32> --payload <file> [options]");
    Console.WriteLine("  dotnet run verify --signature <sig> --vkey <file> [options]");
    Console.WriteLine();
    Console.WriteLine("Commands:");
    Console.WriteLine("  sign     Sign a message using CIP-8 format");
    Console.WriteLine("  verify   Verify a CIP-8 signature");
    Console.WriteLine();
    Console.WriteLine("Sign options:");
    Console.WriteLine("  --skey <file>           Path to payment signing key file (required)");
    Console.WriteLine("  --address <bech32>      Address the message is signed for; must be paid to the --skey key (required)");
    Console.WriteLine("  --payload <file>        Path to payload file to sign (required)");
    Console.WriteLine("  --external-aad <text>   Optional external additional authenticated data");
    Console.WriteLine("  --detached              Create detached signature (payload not included)");
    Console.WriteLine("  --hash-payload          Hash the payload before signing");
    Console.WriteLine("  --output <file>         New file for the signature; an existing file is refused (default: stdout)");
    Console.WriteLine();
    Console.WriteLine("Verify options:");
    Console.WriteLine("  --signature <sig>       CIP-8 signature string or path to file (required)");
    Console.WriteLine("  --vkey <file>           Path to payment verification key file (required)");
    Console.WriteLine("  --payload <file>        Path to payload file (for detached signatures)");
    Console.WriteLine("  --external-aad <text>   External AAD used in signing");
}

static async Task<int> HandleSign(string[] args)
{
    string? skeyPath = null;
    string? address = null;
    string? payloadPath = null;
    string? externalAad = null;
    string? outputPath = null;
    bool detached = false;
    bool hashPayload = false;

    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--skey" when i + 1 < args.Length:
                skeyPath = args[++i];
                break;
            case "--address" when i + 1 < args.Length:
                address = args[++i];
                break;
            case "--payload" when i + 1 < args.Length:
                payloadPath = args[++i];
                break;
            case "--external-aad" when i + 1 < args.Length:
                externalAad = args[++i];
                break;
            case "--output" when i + 1 < args.Length:
                outputPath = args[++i];
                break;
            case "--detached":
                detached = true;
                break;
            case "--hash-payload":
                hashPayload = true;
                break;
            default:
                Console.WriteLine($"Unknown option, or option without its value: {args[i]}");
                ShowHelp();
                return 1;
        }
    }

    if (skeyPath == null || address == null || payloadPath == null)
    {
        Console.WriteLine("Error: Missing required arguments");
        Console.WriteLine("Required: --skey <file> --address <bech32> --payload <file>");
        return 1;
    }

    if (outputPath != null && File.Exists(outputPath))
    {
        Console.WriteLine($"Error: --output {outputPath} already exists; give a new file, so that no key file or earlier signature is overwritten.");
        return 1;
    }

    return await SignMessage(skeyPath, address, payloadPath, externalAad, detached, hashPayload, outputPath).ConfigureAwait(false);
}

static async Task<int> HandleVerify(string[] args)
{
    string? signatureInput = null;
    string? vkeyPath = null;
    string? payloadPath = null;
    string? externalAad = null;

    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--signature" when i + 1 < args.Length:
                signatureInput = args[++i];
                break;
            case "--vkey" when i + 1 < args.Length:
                vkeyPath = args[++i];
                break;
            case "--payload" when i + 1 < args.Length:
                payloadPath = args[++i];
                break;
            case "--external-aad" when i + 1 < args.Length:
                externalAad = args[++i];
                break;
            default:
                Console.WriteLine($"Unknown option, or option without its value: {args[i]}");
                ShowHelp();
                return 1;
        }
    }

    if (signatureInput == null || vkeyPath == null)
    {
        Console.WriteLine("Error: Missing required arguments");
        Console.WriteLine("Required: --signature <sig> --vkey <file>");
        return 1;
    }

    return await VerifySignature(signatureInput, vkeyPath, payloadPath, externalAad).ConfigureAwait(false);
}

static async Task<int> SignMessage(string skeyPath, string bech32, string payloadPath, string? externalAad, bool detached, bool hashPayload, string? outputPath)
{
    string skeyJson = await File.ReadAllTextAsync(skeyPath).ConfigureAwait(false);
    PrivateKey privateKey = KeyFileReader.ReadSigningKey(skeyJson);

    PublicKey publicKey = privateKey.GetPublicKey();

    // Read the payload
    byte[] payloadBytes = await File.ReadAllBytesAsync(payloadPath).ConfigureAwait(false);
    Console.WriteLine($"Payload size: {payloadBytes.Length} bytes");

    Address address = Address.FromBech32(bech32);
    if (!publicKey.ToBlake2b224().AsSpan().SequenceEqual(address.GetPaymentKeyHash()))
    {
        throw new InvalidOperationException("Refused to sign: --address <addr> is not paid to the --skey key; give the address of the key you sign with.");
    }

    Console.WriteLine($"Address: {address.ToBech32()}");

    // Build the COSE_Sign1 message
    CoseSign1Builder builder = new CoseSign1Builder()
        .WithPayload(payloadBytes)
        .WithAddress(address);

    if (externalAad != null)
    {
        _ = builder.WithExternalAad(Encoding.UTF8.GetBytes(externalAad));
    }

    if (detached)
    {
        _ = builder.WithDetachedPayload();
    }

    if (hashPayload)
    {
        _ = builder.HashPayload();
    }

    CoseSign1 coseSign1 = builder.Build(privateKey);

    // Verify the signature before it is shown or written: a signature that fails is neither shown nor written.
    EdDsaCoseSigner signer = new();
    bool verified = signer.VerifyCoseSign1(
        coseSign1,
        publicKey,
        externalAad != null ? Encoding.UTF8.GetBytes(externalAad) : null,
        detached ? payloadBytes : null
    );

    if (!verified)
    {
        Console.WriteLine("\nSelf-verification: FAILED");
        return 1;
    }

    // Convert to CIP-8 format
    string cip8Signature = coseSign1.ToCip8Format();

    Console.WriteLine("\n=== Signature Generated ===");
    Console.WriteLine($"CIP-8 Format: {cip8Signature}");

    if (outputPath != null)
    {
        await File.WriteAllTextAsync(outputPath, cip8Signature).ConfigureAwait(false);
        Console.WriteLine($"\nSignature written to: {outputPath}");
    }

    Console.WriteLine("\nSelf-verification: PASSED");
    return 0;
}

static async Task<int> VerifySignature(string signatureInput, string vkeyPath, string? payloadPath, string? externalAad)
{
    string vkeyJson = await File.ReadAllTextAsync(vkeyPath).ConfigureAwait(false);
    PublicKey publicKey = KeyFileReader.ReadVerificationKey(vkeyJson);

    // Read the signature (could be from file or direct input)
    string cip8Signature = File.Exists(signatureInput)
        ? await File.ReadAllTextAsync(signatureInput).ConfigureAwait(false)
        : signatureInput;

    // Parse the CIP-8 signature
    CoseSign1 coseSign1 = CoseSign1.FromCip8Format(cip8Signature.Trim());

    // Read payload if provided (for detached signatures)
    byte[]? payloadBytes = null;
    if (payloadPath != null)
    {
        payloadBytes = await File.ReadAllBytesAsync(payloadPath).ConfigureAwait(false);
    }

    // Verify the signature
    EdDsaCoseSigner signer = new();
    bool verified = signer.VerifyCoseSign1(
        coseSign1,
        publicKey,
        externalAad != null ? Encoding.UTF8.GetBytes(externalAad) : null,
        payloadBytes
    );

    Console.WriteLine("\n=== Verification Result ===");
    Console.WriteLine($"Status: {(verified ? "VALID" : "INVALID")}");

    // A valid signature shows only that the --vkey key signed: the address the message names may be another key's.
    if (verified)
    {
        Console.WriteLine(DescribeAddress(coseSign1.ProtectedHeaders, publicKey));
    }

    if (!verified)
    {
        Console.WriteLine("\nPossible reasons for verification failure:");
        Console.WriteLine("- Wrong verification key");
        Console.WriteLine("- Missing or incorrect external AAD");
        Console.WriteLine("- Missing payload for detached signature");
        Console.WriteLine("- Signature has been tampered with");
    }

    return verified ? 0 : 1;
}

// The address in a verified message's protected headers, and whether the --vkey key owns it.
static string DescribeAddress(byte[] protectedHeaders, PublicKey key)
{
    Address? address;
    try
    {
        address = protectedHeaders.Length > 0 && CborMap<CborLabel, byte[]>.Read(protectedHeaders).TryGetValue(HeaderLabels.Address, out byte[]? bytes)
            ? Address.FromBytes(bytes)
            : null;
    }
    catch (Exception ex) when (ex is FormatException or ArgumentException)
    {
        return "Address: not readable in the protected headers";
    }

    if (address is null)
    {
        return "Address: none in the protected headers";
    }

    if (address.Type == AddressType.Byron)
    {
        return $"Address: {address.ToBase58()} (ownership not checked: a Byron address)";
    }

    byte[]? keyHash = address.Type == AddressType.Delegation ? address.GetStakeKeyHash() : address.GetPaymentKeyHash();
    return $"Address: {address.ToBech32()} ({(key.ToBlake2b224().AsSpan().SequenceEqual(keyHash) ? "belongs to" : "does NOT belong to")} the --vkey key)";
}
