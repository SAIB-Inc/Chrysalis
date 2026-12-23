using BenchmarkDotNet.Attributes;
using Chrysalis.Crypto;
using Chrysalis.Wallet.Utils;

namespace Chrysalis.Benchmarks;

/// <summary>Shows what it costs to sign and verify with Ed25519, hash with Blake2b-256, and encode and decode Bech32.</summary>
[MemoryDiagnoser]
public class CryptoBenchmarks
{
    private readonly byte[] message = Pattern(1024);
    private readonly byte[] address = Pattern(57);
    private readonly byte[] seedAndPublicKey;
    private readonly byte[] publicKey;
    private readonly byte[] signature;
    private readonly string bech32;

    public CryptoBenchmarks()
    {
        byte[] seed = Pattern(Ed25519.PrivateKeySeedSizeInBytes);
        seedAndPublicKey = Ed25519.SeedAndPublicKeyFromSeed(seed);
        publicKey = Ed25519.PublicKeyFromSeed(seed);
        signature = Ed25519.SignWithSeedAndPublicKey(message, seedAndPublicKey);
        bech32 = Bech32Util.Encode(address, "addr_test");
    }

    [Benchmark] public byte[] SignWithEd25519() => Ed25519.SignWithSeedAndPublicKey(message, seedAndPublicKey);

    [Benchmark] public bool VerifyWithEd25519() => Ed25519.Verify(signature, message, publicKey);

    [Benchmark] public byte[] HashWithBlake2b256() => HashUtil.Blake2b256(message);

    [Benchmark] public string EncodeBech32() => Bech32Util.Encode(address, "addr_test");

    [Benchmark] public byte[] DecodeBech32() => Bech32Util.Decode(bech32).data;

    private static byte[] Pattern(int length) => [.. Enumerable.Range(0, length).Select(index => (byte)index)];
}
