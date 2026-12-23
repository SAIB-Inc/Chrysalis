// Spends a UTxO locked by a Plutus V3 script: the redeemer, the script and the collateral are named, and the rest is balanced.
using System.Globalization;
using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Wallet;

if (args.Length != 5 || Environment.GetEnvironmentVariable("CHRYSALIS_MNEMONIC") is not { } words)
{
    Console.WriteLine("usage: ScriptSpend <kupo url> <ogmios url> <script tx hash> <script output index> <file with the script's compiled code in hex>, with the wallet's words in CHRYSALIS_MNEMONIC");
    return 0;
}

// The wallet's first address on preview, from its words.
HdWallet wallet = HdWallet.FromMnemonic(words, NetworkType.Preview);
string address = wallet.Address.ToBech32();
using Kupmios provider = new(args[0], args[1], NetworkType.Preview);

// The locked output carries its datum inline; the script is not on chain as a reference, so the transaction carries it.
ResolvedInput locked = await provider.GetUtxoByOutRefAsync(TxId.Parse(args[2]), ulong.Parse(args[3], CultureInfo.InvariantCulture))
    ?? throw new InvalidOperationException("No such output.");
List<ResolvedInput> utxos = await provider.GetUtxosAsync([address]);

Transaction tx = await new TxBuilder(provider)
    .AddInput(locked, PlutusInt.Create(42))
    .ProvideScript(PlutusV3Script.Create(Convert.FromHexString((await File.ReadAllTextAsync(args[4])).Trim())))
    .ProvideCollateral(utxos)
    .AddUnspentOutputs(utxos)
    .SetChangeAddress(address)
    .CompleteAsync();
Console.WriteLine($"spent {args[2]}#{args[3]} in {await provider.SubmitTransactionAsync(tx.Sign(wallet))}");
return 0;
