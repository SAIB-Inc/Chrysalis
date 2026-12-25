using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Providers;
using Chrysalis.Wallet;
using Chrysalis.Wallet.Models.Keys;

const ulong PaymentLovelace = 5_000_000UL;

string kupoUrl = RequiredVariable("KUPO_URL");
string ogmiosUrl = RequiredVariable("OGMIOS_URL");
string recipient = RequiredVariable("RECIPIENT");

// One limit for the whole run: the harness allows 15 minutes.
using CancellationTokenSource limit = new(TimeSpan.FromMinutes(14));

// A new wallet. Its words are never printed.
Mnemonic mnemonic = Mnemonic.Generate(24);
HdWallet wallet = HdWallet.FromMnemonic(mnemonic, NetworkType.Testnet);
string sender = wallet.Address.ToBech32();
Console.WriteLine($"Address: {sender}");

using Kupmios provider = new(kupoUrl, ogmiosUrl, NetworkType.Testnet);

// Wait for the faucet's ada.
List<ResolvedInput> utxos = [];
while (utxos.Count == 0)
{
    try
    {
        utxos = await provider.GetUtxosAsync([sender], limit.Token);
    }
    catch (ProviderException ex)
    {
        Console.WriteLine($"Waiting for the indexer: {ex.Message}");
    }

    if (utxos.Count == 0)
    {
        await Task.Delay(TimeSpan.FromSeconds(2), limit.Token);
    }
}

ulong funds = 0;
foreach (ResolvedInput utxo in utxos)
{
    funds += utxo.Output.Amount.Lovelace;
}

Console.WriteLine($"Funds arrived: {utxos.Count} output(s), {funds} lovelace");

// Pay 5 ada. TxBuilder chooses the inputs, prices the fee and adds the change.
Transaction tx = await new TxBuilder(provider)
    .AddUnspentOutputs(utxos)
    .PayLovelace(recipient, PaymentLovelace)
    .SetChangeAddress(sender)
    .CompleteAsync(limit.Token);

TxId txId = await provider.SubmitTransactionAsync(tx.Sign(wallet), limit.Token);
Console.WriteLine($"Submitted transaction id: {txId}");

// Wait for the chain: once the transaction is on it, the sender's outputs no longer hold its inputs.
while ((await provider.GetUtxosAsync([sender], limit.Token)).Exists(utxo => tx.Body.Inputs.Contains(utxo.Outref)))
{
    await Task.Delay(TimeSpan.FromSeconds(2), limit.Token);
}

Console.WriteLine($"On the chain. Transaction id: {txId}");
return 0;

static string RequiredVariable(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"{name} is not set");
