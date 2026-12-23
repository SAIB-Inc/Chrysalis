using System;
using System.Transactions;
using Chrysalis.Codec;
using Chrysalis.Tx.Providers;

// ImplicitUsings is disabled here: Chrysalis adds no using, so Transaction is only System.Transactions.Transaction.
// With the Chrysalis usings leaked in, it would also be Chrysalis.Codec.Types.Cardano.Core.Transaction.Transaction (CS0104).
using UtxoRpc provider = new(new Uri("http://localhost:50051"), NetworkType.Preprod);
Console.WriteLine($"{provider.GetType().Name}, ambient transaction {Transaction.Current is null}");
