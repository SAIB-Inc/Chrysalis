using System.Globalization;
using Chrysalis.Codec;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Providers;
using Chrysalis.Wallet;
using Chrysalis.Wallet.Models.Keys;

// Settings from the environment.
string kupoUrl = Need("KUPO_URL");
string ogmiosUrl = Need("OGMIOS_URL");
string recipient = Need("RECIPIENT");
ulong magic = ulong.Parse(Need("NETWORK_MAGIC"), CultureInfo.InvariantCulture);

// The public networks have their own NetworkType; any other magic is a test network (network id 0).
NetworkType network = magic switch
{
    764824073 => NetworkType.Mainnet,
    1 => NetworkType.Preprod,
    2 => NetworkType.Preview,
    _ => NetworkType.Testnet,
};

using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(14));
CancellationToken ct = cts.Token;

// 1. A new wallet. Its words stay in memory and are never printed.
Mnemonic mnemonic = Mnemonic.Generate(24);
HdWallet wallet = HdWallet.FromMnemonic(mnemonic, network);
string address = wallet.Address.ToBech32();
Console.WriteLine($"Network magic {magic}, using NetworkType.{network}");
Console.WriteLine($"Wallet address: {address}");
Console.WriteLine(address);

using Kupmios provider = new(kupoUrl, ogmiosUrl, network);

// 2. Wait until the faucet's ada is at the address.
List<ResolvedInput> utxos = [];
DateTime lastNote = DateTime.MinValue;
while (true)
{
    ct.ThrowIfCancellationRequested();
    try
    {
        utxos = await provider.GetUtxosAsync([address], ct);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        Console.WriteLine($"UTxO read failed, retrying: {ex.GetType().Name}: {ex.Message}");
        utxos = [];
    }

    ulong total = 0;
    foreach (ResolvedInput utxo in utxos)
    {
        total += utxo.Output.Amount.Lovelace;
    }

    if (total > 0)
    {
        Console.WriteLine($"Faucet funds arrived: {total} lovelace in {utxos.Count} UTxO(s)");
        break;
    }

    if (DateTime.UtcNow - lastNote > TimeSpan.FromSeconds(30))
    {
        Console.WriteLine("Waiting for the faucet...");
        lastNote = DateTime.UtcNow;
    }

    await Task.Delay(TimeSpan.FromSeconds(3), ct);
}

// 3. Pay 5 ada to RECIPIENT; TxBuilder picks inputs, prices the fee and adds change.
const ulong FiveAda = 5_000_000;
var tx = await new TxBuilder(provider)
    .AddUnspentOutputs(utxos)
    .PayLovelace(recipient, FiveAda)
    .SetChangeAddress(address)
    .CompleteAsync(ct);
var signed = tx.Sign(wallet);
var submitted = await provider.SubmitTransactionAsync(signed, ct);
Chrysalis.Codec.Types.TxId txId = Chrysalis.Codec.Types.TxId.Parse(submitted.ToString()!);
Console.WriteLine($"Submitted transaction {txId}, fee {tx.Body.Fee} lovelace");

// 4. Wait until the transaction is on the chain: Kupo knows its outputs only once a block holds it.
lastNote = DateTime.MinValue;
while (true)
{
    ct.ThrowIfCancellationRequested();
    bool onChain = false;
    try
    {
        for (ulong index = 0; index < 2 && !onChain; index++)
        {
            onChain = await provider.GetUtxoByOutRefAsync(txId, index, ct) is not null;
        }
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        Console.WriteLine($"Lookup failed, retrying: {ex.GetType().Name}: {ex.Message}");
    }

    if (onChain)
    {
        break;
    }

    if (DateTime.UtcNow - lastNote > TimeSpan.FromSeconds(30))
    {
        Console.WriteLine("Waiting for the transaction to reach the chain...");
        lastNote = DateTime.UtcNow;
    }

    await Task.Delay(TimeSpan.FromSeconds(3), ct);
}

Console.WriteLine("Payment is on the chain.");
Console.WriteLine($"Transaction id: {txId}");
return 0;

static string Need(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"{name} is not set");
