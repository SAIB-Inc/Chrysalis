using Chrysalis.Codec;
using Chrysalis.Wallet.Models.Addresses;
using Chrysalis.Wallet.Models.Enums;
using Chrysalis.Wallet.Models.Keys;

namespace Chrysalis.Wallet;

/// <summary>
/// A CIP-1852 wallet restored from a mnemonic: the base and reward addresses of one account and address index, with the keys that sign for them.
/// It holds the private keys as they are and does not clear them.
/// </summary>
public sealed class HdWallet
{
    private HdWallet(PrivateKey paymentKey, PrivateKey stakeKey, NetworkType network)
    {
        PublicKey stakePublicKey = stakeKey.GetPublicKey();
        Address = Address.FromPublicKeys(network, AddressType.Base, paymentKey.GetPublicKey(), stakePublicKey);
        StakeAddress = Address.FromPublicKeys(network, AddressType.Delegation, stakePublicKey);
        PaymentKey = paymentKey;
        StakeKey = stakeKey;
        Network = network;
    }

    /// <summary>Gets the base address of the payment key at m/1852'/1815'/account'/0/addressIndex and the stake key at m/1852'/1815'/account'/2/0.</summary>
    public Address Address { get; }

    /// <summary>Gets the reward address of the stake key, the address a withdrawal is made from.</summary>
    public Address StakeAddress { get; }

    /// <summary>Gets the payment private key at m/1852'/1815'/account'/0/addressIndex.</summary>
    public PrivateKey PaymentKey { get; }

    /// <summary>Gets the stake private key at m/1852'/1815'/account'/2/0.</summary>
    public PrivateKey StakeKey { get; }

    /// <summary>Gets the network of both addresses.</summary>
    public NetworkType Network { get; }

    /// <summary>Restores the wallet of a space-separated English mnemonic phrase.</summary>
    /// <param name="words">The space-separated mnemonic phrase.</param>
    /// <param name="network">The network of the addresses.</param>
    /// <param name="passphrase">The optional CIP-3 (Icarus) password, used as its UTF-8 bytes without Unicode normalisation; it is not a BIP-39 passphrase, and a wallet that takes the same text as one derives other keys.</param>
    /// <param name="account">The CIP-1852 account index.</param>
    /// <param name="addressIndex">The payment key's address index.</param>
    /// <returns>The restored wallet.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="words"/> or <paramref name="passphrase"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="account"/> or <paramref name="addressIndex"/> is negative.</exception>
    /// <exception cref="FormatException"><paramref name="words"/> holds a word that is not in the English word list, a number of words other than 12, 15, 18, 21 or 24, or a checksum that does not match.</exception>
    public static HdWallet FromMnemonic(string words, NetworkType network, string passphrase = "", int account = 0, int addressIndex = 0) =>
        FromMnemonic(Mnemonic.Restore(words), network, passphrase, account, addressIndex);

    /// <summary>Restores the wallet of a mnemonic.</summary>
    /// <param name="mnemonic">The mnemonic.</param>
    /// <param name="network">The network of the addresses.</param>
    /// <param name="passphrase">The optional CIP-3 (Icarus) password, used as its UTF-8 bytes without Unicode normalisation; it is not a BIP-39 passphrase, and a wallet that takes the same text as one derives other keys.</param>
    /// <param name="account">The CIP-1852 account index.</param>
    /// <param name="addressIndex">The payment key's address index.</param>
    /// <returns>The restored wallet.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="mnemonic"/> or <paramref name="passphrase"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="account"/> or <paramref name="addressIndex"/> is negative.</exception>
    public static HdWallet FromMnemonic(Mnemonic mnemonic, NetworkType network, string passphrase = "", int account = 0, int addressIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(mnemonic);

        PrivateKey accountKey = mnemonic.GetRootKey(passphrase).DeriveCardanoAccountKey(account);
        return new(accountKey.DerivePaymentKey(addressIndex), accountKey.DeriveStakeKey(), network);
    }
}
