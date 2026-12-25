// Sends ada three ways: TxBuilder (signed and submitted), then TransactionBuilder and a template (built only).
using System.Globalization;
using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Wallet;

if (args.Length != 4 || Environment.GetEnvironmentVariable("CHRYSALIS_MNEMONIC") is not { } words)
{
    Console.WriteLine("usage: SendAda <kupo url> <ogmios url> <recipient address> <lovelace>, with the wallet's words in CHRYSALIS_MNEMONIC");
    return 0;
}

// The wallet's first address on preview, from its words.
// For a new wallet, call Mnemonic.Generate() (Chrysalis.Wallet.Models.Keys) once, save its Words in a secret place (nothing else restores the wallet), and fund the address first.
HdWallet wallet = HdWallet.FromMnemonic(words, NetworkType.Preview);
string sender = wallet.Address.ToBech32();
ulong lovelace = ulong.Parse(args[3], CultureInfo.InvariantCulture);
using Kupmios provider = new(args[0], args[1], NetworkType.Preview);
List<ResolvedInput> utxos = await provider.GetUtxosAsync([sender]);

// TxBuilder chooses the inputs, prices the fee and adds the change.
Transaction tx = await new TxBuilder(provider)
    .AddUnspentOutputs(utxos)
    .PayLovelace(args[2], lovelace)
    .SetChangeAddress(sender)
    .CompleteAsync();
TxId txId = await provider.SubmitTransactionAsync(tx.Sign(wallet));
Console.WriteLine($"TxBuilder: submitted {txId}, fee {tx.Body.Fee}");

// TransactionBuilder: the input is named, and CalculateFee sets the fee and the change.
ResolvedInput input = utxos.MaxBy(utxo => utxo.Output.Amount.Lovelace) ?? throw new InvalidOperationException("The wallet has no UTxO.");
Transaction low = TransactionBuilder.Create(await provider.GetParametersAsync())
    .AddInput(input.Outref)
    .AddOutput(new OutputBuilder(args[2], Lovelace.Create(lovelace)))
    .CalculateFee([], changeAddress: sender, resolvedInputs: [input])
    .Build();
Console.WriteLine($"TransactionBuilder: fee {low.Body.Fee}");

// A template: the parties are named once, and the amount is the template's parameter.
TransactionTemplate<ulong> template = TransactionTemplateBuilder.Create<ulong>(provider)
    .AddStaticParty("sender", sender, isChange: true)
    .AddStaticParty("payee", args[2])
    .AddInput((options, _) => options.From = "sender")
    .AddOutput((options, amount) =>
    {
        options.To = "payee";
        options.Amount = Lovelace.Create(amount);
    })
    .Build();
Transaction viaTemplate = await template(lovelace);
Console.WriteLine($"template: fee {viaTemplate.Body.Fee}");

// Wait for the chain: once the transaction is on it, the sender's outputs no longer hold its inputs. The wait gives up after ten minutes;
// another transaction that spends the same inputs ends it too.
using CancellationTokenSource limit = new(TimeSpan.FromMinutes(10));
while ((await provider.GetUtxosAsync([sender], limit.Token)).Exists(utxo => tx.Body.Inputs.Contains(utxo.Outref)))
{
    await Task.Delay(TimeSpan.FromSeconds(10), limit.Token);
}
Console.WriteLine("TxBuilder: on the chain");
return 0;
