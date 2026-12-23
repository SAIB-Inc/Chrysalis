// Sends lovelace through a node: builds the transaction with the node as data provider, signs it, and submits it.
using System.Globalization;

if (args.Length != 3 || Environment.GetEnvironmentVariable("CHRYSALIS_MNEMONIC") is not { } words)
{
    Console.WriteLine("usage: NodeSubmit <node socket path> <bech32 receiver> <lovelace>, with the wallet's words in CHRYSALIS_MNEMONIC");
    return 0;
}

// The wallet's first address on preview, from its words.
HdWallet wallet = HdWallet.FromMnemonic(words, NetworkType.Preview);
await using Ouroboros node = new(args[0], NetworkType.Preview);

Transaction unsigned = await new TxBuilder(node)
    .From(wallet.Address)
    .PayLovelace(args[1], ulong.Parse(args[2], CultureInfo.InvariantCulture))
    .CompleteAsync();
TxId id = await node.SubmitTransactionAsync(unsigned.Sign(wallet));

Console.WriteLine($"submitted {id}");
return 0;
