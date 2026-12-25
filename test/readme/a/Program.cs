using System.Globalization;
using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Providers;
using Chrysalis.Wallet;
using Chrysalis.Wallet.Models.Keys;

// Settings from the environment.
string? kupoUrl = Environment.GetEnvironmentVariable("KUPO_URL");
string? ogmiosUrl = Environment.GetEnvironmentVariable("OGMIOS_URL");
string? magicText = Environment.GetEnvironmentVariable("NETWORK_MAGIC");
string? recipient = Environment.GetEnvironmentVariable("RECIPIENT");
if (string.IsNullOrWhiteSpace(kupoUrl) || string.IsNullOrWhiteSpace(ogmiosUrl) || string.IsNullOrWhiteSpace(recipient))
{
    Console.WriteLine("Set KUPO_URL, OGMIOS_URL, NETWORK_MAGIC and RECIPIENT.");
    return 2;
}
recipient = recipient.Trim();
Console.WriteLine($"Network magic: {magicText}");

const ulong SendLovelace = 5_000_000UL;
using CancellationTokenSource limit = new(TimeSpan.FromMinutes(13));
CancellationToken ct = limit.Token;

// A new wallet. Its words are never printed.
Mnemonic mnemonic = Mnemonic.Generate(24);
HdWallet wallet = HdWallet.FromMnemonic(mnemonic, NetworkType.Testnet);
string sender = wallet.Address.ToBech32();
Console.WriteLine($"Wallet address: {sender}");

using Kupmios provider = new(kupoUrl, ogmiosUrl, NetworkType.Testnet);

// Wait for the faucet's ada.
Console.WriteLine("Waiting for the faucet's ada...");
List<ResolvedInput> utxos = [];
DateTime firstSeen = DateTime.MinValue;
while (true)
{
    ct.ThrowIfCancellationRequested();
    try
    {
        utxos = await provider.GetUtxosAsync([sender], ct);
        ulong total = 0;
        foreach (ResolvedInput u in utxos)
        {
            total += u.Output.Amount.Lovelace;
        }
        if (utxos.Count > 0)
        {
            if (firstSeen == DateTime.MinValue) { firstSeen = DateTime.UtcNow; }
            Console.WriteLine($"Seen {utxos.Count} output(s), {total} lovelace.");
            // Enough for 5 ada, the fee and a change output; or go on after a minute with what there is.
            if (total >= SendLovelace + 1_500_000UL || DateTime.UtcNow - firstSeen > TimeSpan.FromSeconds(60))
            {
                break;
            }
        }
    }
    catch (ProviderException ex)
    {
        Console.WriteLine($"Read failed, retrying: {ex.Message}");
    }
    await Task.Delay(TimeSpan.FromSeconds(2), ct);
}
Console.WriteLine("The faucet's ada has arrived.");

// Build, sign and submit the payment.
Transaction tx = await new TxBuilder(provider)
    .AddUnspentOutputs(utxos)
    .PayLovelace(recipient, SendLovelace)
    .SetChangeAddress(sender)
    .CompleteAsync(ct);
var submitted = await provider.SubmitTransactionAsync(tx.Sign(wallet), ct);
string txIdText = submitted.ToString()!;
Console.WriteLine($"Submitted transaction: {txIdText}");

// Wait until the payment is on the chain: one of its two outputs shows up in Kupo.
TxId txId = TxId.Parse(txIdText);
while (true)
{
    ct.ThrowIfCancellationRequested();
    try
    {
        ResolvedInput? first = await provider.GetUtxoByOutRefAsync(txId, 0UL, ct);
        ResolvedInput? second = await provider.GetUtxoByOutRefAsync(txId, 1UL, ct);
        if (first is not null || second is not null)
        {
            break;
        }
    }
    catch (ProviderException ex)
    {
        Console.WriteLine($"Read failed, retrying: {ex.Message}");
    }
    await Task.Delay(TimeSpan.FromSeconds(2), ct);
}
Console.WriteLine("The payment is on the chain.");
Console.WriteLine($"Transaction id: {txIdText}");
return 0;
