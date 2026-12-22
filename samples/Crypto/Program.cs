// Ed25519 with Chrysalis.Crypto: a key pair from a seed, a signature, and its verification.
using Chrysalis.Crypto;

// RFC 8032's first test seed, so the output is the same on every run. Never use it for a real key.
byte[] seed = Convert.FromHexString("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60");
byte[] privateKey = Ed25519.SeedAndPublicKeyFromSeed(seed);
byte[] publicKey = Ed25519.PublicKeyFromSeed(seed);

byte[] message = "hello cardano"u8.ToArray();
byte[] signature = Ed25519.SignWithSeedAndPublicKey(message, privateKey);

bool valid = Ed25519.Verify(signature, message, publicKey);
bool changed = Ed25519.Verify(signature, "hello cardan0"u8.ToArray(), publicKey);

Console.WriteLine($"public key {Convert.ToHexStringLower(publicKey)}");
Console.WriteLine($"signature  {Convert.ToHexStringLower(signature)}");
Console.WriteLine($"verifies   {valid}");
Console.WriteLine($"if altered {changed}");
return valid && !changed ? 0 : 1;
