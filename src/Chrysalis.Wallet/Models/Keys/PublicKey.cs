using Chrysalis.Codec.Types;
using Chrysalis.Crypto;
using Chrysalis.Wallet.Models.Enums;
using Chrysalis.Wallet.Utils;

namespace Chrysalis.Wallet.Models.Keys;

/// <summary>
/// Represents a Cardano Ed25519 public key with an associated chain code.
/// </summary>
public class PublicKey
{
    private readonly byte[] _key;
    private readonly byte[] _chaincode;

    /// <summary>
    /// Initializes a public key that holds copies of the given bytes.
    /// </summary>
    /// <param name="key">The 32-byte public key bytes.</param>
    /// <param name="chaincode">The 32-byte chain code for extended key derivation, or empty for non-extended keys.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="key"/> is not 32 bytes, or <paramref name="chaincode"/> is neither empty nor 32 bytes.</exception>
    public PublicKey(byte[] key, byte[] chaincode)
        : this(Checked(key, chaincode), chaincode, copy: true)
    {
    }

    /// <summary>Takes the given arrays, copying them only when <paramref name="copy"/> is set; the caller must not change an uncopied array afterwards.</summary>
    internal PublicKey(byte[] key, byte[] chaincode, bool copy)
    {
        _key = copy ? [.. key ?? []] : key;
        _chaincode = copy ? [.. chaincode ?? []] : chaincode;
    }

    /// <summary>
    /// Gets the public key bytes.
    /// </summary>
    public ReadOnlyMemory<byte> Key => _key;

    /// <summary>
    /// Gets the chain code bytes.
    /// </summary>
    public ReadOnlyMemory<byte> Chaincode => _chaincode;

    private static byte[] Checked(byte[] key, byte[] chaincode)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length != Ed25519.PublicKeySizeInBytes)
        {
            throw new ArgumentException($"Must be {Ed25519.PublicKeySizeInBytes} bytes, not {key.Length}.", nameof(key));
        }

        return chaincode is null || chaincode.Length is 0 or Bip32Util.ChainCodeSize
            ? key
            : throw new ArgumentException($"Must be empty or {Bip32Util.ChainCodeSize} bytes, not {chaincode.Length}.", nameof(chaincode));
    }

    /// <summary>
    /// Derives a soft child public key at the specified index using BIP32-Ed25519 V2.
    /// </summary>
    /// <param name="index">The non-hardened derivation index, 0 to 2^31 - 1.</param>
    /// <returns>The derived child public key.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">This key is not a valid 32-byte canonical Ed25519 extended public key with a 32-byte chain code.</exception>
    public PublicKey Derive(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);

        if (Key.Length != Ed25519.PublicKeySizeInBytes)
        {
            throw new InvalidOperationException($"A public key must be {Ed25519.PublicKeySizeInBytes} bytes to derive child keys, not {Key.Length}.");
        }

        if (Chaincode.Length != Bip32Util.ChainCodeSize)
        {
            throw new InvalidOperationException($"A chain code must be {Bip32Util.ChainCodeSize} bytes to derive child keys, not {Chaincode.Length}.");
        }

        Span<byte> z = stackalloc byte[64];
        byte[] childChaincode = new byte[Bip32Util.ChainCodeSize];
        Bip32Util.DeriveChildHmac(Key.Span, Chaincode.Span, (uint)index, z, childChaincode);
        byte[] zPoint = Bip32Util.PointOfTrunc28Mul8(z[..32]);
        try
        {
            return new PublicKey(Ed25519.PointAdd(Key.Span, zPoint), childChaincode, copy: false);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException("The public key is not a valid canonical Ed25519 curve point.", ex);
        }
    }

    /// <summary>
    /// Derives a soft child public key using a CIP-1852 role type.
    /// </summary>
    /// <param name="roleType">The CIP-1852 role type.</param>
    /// <returns>The derived role-level public key.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="roleType"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">This key is not a valid 32-byte canonical Ed25519 extended public key with a 32-byte chain code.</exception>
    public PublicKey Derive(RoleType roleType) => Derive((int)roleType);

    /// <summary>
    /// Derives a payment public key at role=ExternalChain for the given index.
    /// Intended to be called on an account-level extended public key.
    /// </summary>
    /// <param name="index">The address index (default 0).</param>
    /// <returns>The payment public key.</returns>
    /// <exception cref="ArgumentOutOfRangeException">On a valid extended public key, <paramref name="index"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">This key is not a valid 32-byte canonical Ed25519 extended public key with a 32-byte chain code.</exception>
    public PublicKey DerivePaymentKey(int index = 0) =>
        Derive(RoleType.ExternalChain).Derive(index);

    /// <summary>
    /// Derives a stake public key at role=Staking for the given index.
    /// Intended to be called on an account-level extended public key.
    /// </summary>
    /// <param name="index">The address index (default 0).</param>
    /// <returns>The staking public key.</returns>
    /// <exception cref="ArgumentOutOfRangeException">On a valid extended public key, <paramref name="index"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">This key is not a valid 32-byte canonical Ed25519 extended public key with a 32-byte chain code.</exception>
    public PublicKey DeriveStakeKey(int index = 0) =>
        Derive(RoleType.Staking).Derive(index);

    /// <summary>
    /// Verifies a message signature using the Ed25519 algorithm.
    /// </summary>
    /// <param name="message">The original message bytes.</param>
    /// <param name="signature">The signature bytes to verify.</param>
    /// <returns><see langword="true"/> if the signature is valid; <see langword="false"/> if it is not, including a signature that is not 64 bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> or <paramref name="signature"/> is <see langword="null"/>.</exception>
    public bool Verify(byte[] message, byte[] signature)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(signature);

        return signature.Length == Ed25519.SignatureSizeInBytes && Ed25519.Verify(signature, message, Key.Span);
    }

    /// <summary>
    /// Returns the lowercase hexadecimal string representation of the public key.
    /// </summary>
    /// <returns>The hex-encoded public key string.</returns>
    public string ToHex() => Convert.ToHexStringLower(Key.Span);

    /// <summary>
    /// Computes the Blake2b-224 hash of the public key bytes.
    /// </summary>
    /// <returns>The 28-byte Blake2b-224 hash.</returns>
    public byte[] ToBlake2b224() => HashUtil.Blake2b224(Key.Span);

    /// <summary>
    /// Computes the key hash: the Blake2b-224 hash of the public key bytes.
    /// </summary>
    /// <returns>The key hash.</returns>
    public KeyHash ToKeyHash() => new(ToBlake2b224());

    /// <inheritdoc/>
    public override bool Equals(object? obj)
    {
        if (obj == null || GetType() != obj.GetType())
        {
            return false;
        }

        PublicKey other = (PublicKey)obj;
        return Key.Span.SequenceEqual(other.Key.Span) && Chaincode.Span.SequenceEqual(other.Chaincode.Span);
    }

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Convert.ToHexString(Key.Span), Convert.ToHexString(Chaincode.Span));
}
