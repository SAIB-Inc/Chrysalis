// Three data providers behind the one interface: each answers the same two calls, the protocol parameters and the unspent outputs.
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Providers;

if (args.Length != 5)
{
    Console.WriteLine("usage: Providers <kupo url> <ogmios url> <utxorpc url> <blockfrost url> <bech32 address>");
    return 0;
}

// The key of the Blockfrost host, when it wants one, comes from the environment.
string apiKey = Environment.GetEnvironmentVariable("CHRYSALIS_BLOCKFROST_API_KEY") ?? string.Empty;
using Kupmios kupmios = new(args[0], args[1], NetworkType.Preprod);
using UtxoRpc utxoRpc = new(new Uri(args[2]), NetworkType.Preprod);
using Blockfrost blockfrost = new(apiKey, NetworkType.Preprod, args[3]);
ICardanoDataProvider[] providers = [kupmios, utxoRpc, blockfrost];

foreach (ICardanoDataProvider provider in providers)
{
    ProtocolParams parameters = await provider.GetParametersAsync();
    List<ResolvedInput> utxos = await provider.GetUtxosAsync([args[4]]);
    Console.WriteLine($"{provider.GetType().Name}: fee per byte {parameters.MinFeeA}, {utxos.Count} unspent outputs");
}

return 0;
