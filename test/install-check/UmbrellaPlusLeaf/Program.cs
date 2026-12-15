using Chrysalis.Tx.Providers;
using Chrysalis.Wallet.Models.Enums;

using UtxoRpc provider = new(new Uri("http://localhost:50051"), NetworkType.Preprod);
Console.WriteLine(provider.GetType().Name);
