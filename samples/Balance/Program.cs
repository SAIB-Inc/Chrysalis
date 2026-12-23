// The balance of an address through Koios: its unspent outputs and their lovelace added up.
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Providers;

if (args.Length != 2)
{
    Console.WriteLine("usage: Balance <koios url> <bech32 address>");
    return 0;
}

// A bearer token, when the service wants one, comes from the environment.
string token = Environment.GetEnvironmentVariable("CHRYSALIS_KOIOS_TOKEN") ?? string.Empty;
using Koios koios = new(NetworkType.Preprod, token, args[0]);
List<ResolvedInput> utxos = await koios.GetUtxosAsync([args[1]]);

ulong lovelace = 0;
foreach (ResolvedInput utxo in utxos)
{
    lovelace += utxo.Output.Amount.Lovelace;
}

Console.WriteLine($"{utxos.Count} unspent outputs, {lovelace} lovelace");
return 0;
