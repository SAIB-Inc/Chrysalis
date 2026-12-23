using Chrysalis.Codec;
using Chrysalis.Wallet.Models.Enums;
using Chrysalis.Wallet.Models.Keys;
using Chrysalis.Wallet.Utils;

namespace Chrysalis.Wallet.Test;

public sealed class HdWalletTests
{
    private const string Words = TestVectors.Bip39ZeroEntropy12;

    // The key hashes at m/1852'/1815'/0'/0/0 and m/1852'/1815'/0'/2/0 of the zero-entropy vector, and the addresses of those keys: the values AddressTests derives one step at a time.
    private const string ExpectedPaymentHash = "0fdc780023d8be7c9ff3a6bdc0d8d3b263bd0cc12448c40948efbf42";
    private const string ExpectedStakeHash = "e557890352095f1cf6fd2b7d1a28e3c3cb029f48cf34ff890a28d176";
    private const string ExpectedMainnetBase = "addr1qy8ac7qqy0vtulyl7wntmsxc6wex80gvcyjy33qffrhm7sh927ysx5sftuw0dlft05dz3c7revpf7jx0xnlcjz3g69mq4afdhv";
    private const string ExpectedMainnetStake = "stake1u8j40zgr2gy4788kl54h6x3gu0pukq5lfr8nflufpg5dzaskqlx2l";
    private const string ExpectedTestnetBase = "addr_test1qq8ac7qqy0vtulyl7wntmsxc6wex80gvcyjy33qffrhm7sh927ysx5sftuw0dlft05dz3c7revpf7jx0xnlcjz3g69mqkt5dmn";
    private const string ExpectedTestnetStake = "stake_test1urj40zgr2gy4788kl54h6x3gu0pukq5lfr8nflufpg5dzas324ywz";

    [Theory]
    [InlineData(NetworkType.Mainnet, ExpectedMainnetBase, ExpectedMainnetStake)]
    [InlineData(NetworkType.Testnet, ExpectedTestnetBase, ExpectedTestnetStake)]
    [InlineData(NetworkType.Preprod, ExpectedTestnetBase, ExpectedTestnetStake)]
    public void FromMnemonic_GivesTheBaseAndRewardAddressesOfTheVector(NetworkType network, string address, string stakeAddress)
    {
        HdWallet wallet = HdWallet.FromMnemonic(Words, network);

        Assert.Equal(network, wallet.Network);
        Assert.Equal(address, wallet.Address.ToBech32());
        Assert.Equal(stakeAddress, wallet.StakeAddress.ToBech32());
    }

    [Fact]
    public void FromMnemonic_GivesThePaymentAndStakeKeysOfTheVectorsKeyHashes()
    {
        HdWallet wallet = HdWallet.FromMnemonic(Words, NetworkType.Mainnet);

        Assert.Equal(ExpectedPaymentHash, Convert.ToHexStringLower(HashUtil.Blake2b224(wallet.PaymentKey.GetPublicKey().Key.Span)));
        Assert.Equal(ExpectedStakeHash, Convert.ToHexStringLower(HashUtil.Blake2b224(wallet.StakeKey.GetPublicKey().Key.Span)));
    }

    [Fact]
    public void FromMnemonic_Mnemonic_GivesTheWalletOfItsWords()
    {
        HdWallet fromWords = HdWallet.FromMnemonic(Words, NetworkType.Mainnet, "passphrase", account: 1, addressIndex: 2);
        HdWallet fromMnemonic = HdWallet.FromMnemonic(Mnemonic.Restore(Words), NetworkType.Mainnet, "passphrase", account: 1, addressIndex: 2);

        Assert.Equal(fromWords.Address.ToBech32(), fromMnemonic.Address.ToBech32());
        Assert.Equal(fromWords.StakeAddress.ToBech32(), fromMnemonic.StakeAddress.ToBech32());
        Assert.Equal(PublicKeyHex(fromWords.PaymentKey), PublicKeyHex(fromMnemonic.PaymentKey));
        Assert.Equal(PublicKeyHex(fromWords.StakeKey), PublicKeyHex(fromMnemonic.StakeKey));
    }

    [Fact]
    public void FromMnemonic_AccountAndAddressIndex_FollowTheCip1852Paths()
    {
        PrivateKey accountKey = Mnemonic.Restore(Words).GetRootKey("passphrase")
            .Derive(PurposeType.Shelley, DerivationType.Hard)
            .Derive(CoinType.Ada, DerivationType.Hard)
            .Derive(3, DerivationType.Hard);

        HdWallet wallet = HdWallet.FromMnemonic(Words, NetworkType.Mainnet, "passphrase", account: 3, addressIndex: 5);

        Assert.Equal(PublicKeyHex(accountKey.Derive(RoleType.ExternalChain).Derive(5)), PublicKeyHex(wallet.PaymentKey));
        Assert.Equal(PublicKeyHex(accountKey.Derive(RoleType.Staking).Derive(0)), PublicKeyHex(wallet.StakeKey));
    }

    [Fact]
    public void FromMnemonic_AddressIndex_ChangesThePaymentKeyAndKeepsTheStakeKey()
    {
        HdWallet first = HdWallet.FromMnemonic(Words, NetworkType.Mainnet);
        HdWallet second = HdWallet.FromMnemonic(Words, NetworkType.Mainnet, addressIndex: 1);

        Assert.NotEqual(first.Address.ToBech32(), second.Address.ToBech32());
        Assert.NotEqual(PublicKeyHex(first.PaymentKey), PublicKeyHex(second.PaymentKey));
        Assert.Equal(first.StakeAddress.ToBech32(), second.StakeAddress.ToBech32());
        Assert.Equal(PublicKeyHex(first.StakeKey), PublicKeyHex(second.StakeKey));
    }

    [Fact]
    public void FromMnemonic_Account_ChangesBothKeys()
    {
        HdWallet first = HdWallet.FromMnemonic(Words, NetworkType.Mainnet);
        HdWallet second = HdWallet.FromMnemonic(Words, NetworkType.Mainnet, account: 1);

        Assert.NotEqual(PublicKeyHex(first.PaymentKey), PublicKeyHex(second.PaymentKey));
        Assert.NotEqual(PublicKeyHex(first.StakeKey), PublicKeyHex(second.StakeKey));
    }

    [Fact]
    public void FromMnemonic_Passphrase_ChangesBothKeys()
    {
        HdWallet first = HdWallet.FromMnemonic(Words, NetworkType.Mainnet);
        HdWallet second = HdWallet.FromMnemonic(Words, NetworkType.Mainnet, "passphrase");

        Assert.NotEqual(PublicKeyHex(first.PaymentKey), PublicKeyHex(second.PaymentKey));
        Assert.NotEqual(PublicKeyHex(first.StakeKey), PublicKeyHex(second.StakeKey));
    }

    [Fact]
    public void FromMnemonic_ANegativeAccountOrAddressIndex_Throws()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => HdWallet.FromMnemonic(Words, NetworkType.Mainnet, account: -1));
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => HdWallet.FromMnemonic(Words, NetworkType.Mainnet, addressIndex: -1));
    }

    [Fact]
    public void FromMnemonic_NoMnemonicOrWords_Throws()
    {
        _ = Assert.Throws<ArgumentNullException>(() => HdWallet.FromMnemonic((Mnemonic)null!, NetworkType.Mainnet));
        _ = Assert.Throws<ArgumentNullException>(() => HdWallet.FromMnemonic((string)null!, NetworkType.Mainnet));
    }

    // The wallet holds private keys and writes none of them: ToString is the object's own.
    [Fact]
    public void ToString_GivesTheTypeName() =>
        Assert.Equal(typeof(HdWallet).FullName, HdWallet.FromMnemonic(Words, NetworkType.Mainnet).ToString());

    private static string PublicKeyHex(PrivateKey key) => Convert.ToHexStringLower(key.GetPublicKey().Key.Span);
}
