// Hands a draft from TransactionBuilder to TxBuilder.CompleteAsync, bare and priced first, and prints the fees.
using Chrysalis.Codec;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

if (args.Length != 4)
{
    Console.WriteLine("usage: DraftHandOver <kupo url> <ogmios url> <wallet address> <recipient address>");
    return 0;
}

using Kupmios provider = new(args[0], args[1], NetworkType.Preview);
List<ResolvedInput> utxos = await provider.GetUtxosAsync([args[2]]);
ResolvedInput funds = utxos.MaxBy(utxo => utxo.Output.Amount.Lovelace) ?? throw new InvalidOperationException("The wallet has no UTxO.");

// A bare draft holds only an output: TxBuilder chooses the inputs, prices the fee and adds the change.
TransactionBuilder bare = new TransactionBuilder().AddOutput(new OutputBuilder(args[3], Lovelace.Create(2_000_000)));
Transaction first = await new TxBuilder(provider)
    .AddUnspentOutputs(utxos)
    .SetChangeAddress(args[2])
    .CompleteAsync(bare);

// A priced draft holds an input, an output and a fee from CalculateFee: TxBuilder keeps the input and the output and prices them again.
TransactionBuilder priced = TransactionBuilder.Create(await provider.GetParametersAsync())
    .AddInput(funds.Outref)
    .AddOutput(new OutputBuilder(args[3], Lovelace.Create(2_000_000)))
    .CalculateFee([], resolvedInputs: [funds]);
ulong draftFee = priced.Fee;
Transaction second = await new TxBuilder(provider)
    .AddUnspentOutputs(utxos)
    .SetChangeAddress(args[2])
    .CompleteAsync(priced);

Console.WriteLine($"bare draft: fee {first.Body.Fee}");
Console.WriteLine($"priced draft: fee {draftFee}, then {second.Body.Fee}");
return 0;
