// Mints one token under a native script that this wallet's key signs, with a message as metadata, and submits it.
using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Wallet;

if (args.Length != 2 || Environment.GetEnvironmentVariable("CHRYSALIS_MNEMONIC") is not { } words)
{
    Console.WriteLine("usage: MintWithMetadata <kupo url> <ogmios url>, with the wallet's words in CHRYSALIS_MNEMONIC");
    return 0;
}

// The wallet's first address on preview, from its words.
HdWallet wallet = HdWallet.FromMnemonic(words, NetworkType.Preview);
using Kupmios provider = new(args[0], args[1], NetworkType.Preview);

// The policy is a native script: minting needs this key's signature and no other.
NativeScript policy = ScriptPubKey.Create(wallet.PaymentKey.GetPublicKey().ToKeyHash());
PolicyId policyId = PolicyId.Parse(policy.HashHex());
string assetName = Convert.ToHexStringLower("SampleToken"u8);

Transaction tx = await new TxBuilder(provider)
    .From(wallet.Address)
    .AddMint(policyId, new() { [assetName] = 1 }, policy)
    .AddMetadata(674, MetadatumText.Create("minted with Chrysalis"))
    .CompleteAsync();
Console.WriteLine($"minted {policyId}.{assetName} in {await provider.SubmitTransactionAsync(tx.Sign(wallet))}");
return 0;
