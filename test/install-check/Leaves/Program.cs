using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Providers;
using Chrysalis.Wallet.Models.Enums;

using Blockfrost provider = new("placeholder", NetworkType.Preprod);
Console.WriteLine($"{provider.GetType().Name}, {nameof(TransactionBuilder)}, {nameof(Koios)}, {nameof(Kupmios)}");
