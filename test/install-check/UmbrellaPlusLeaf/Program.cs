using Chrysalis.Codec;
using Chrysalis.Tx.Providers;

using UtxoRpc provider = new(new Uri("http://localhost:50051"), NetworkType.Preprod);
Console.WriteLine(provider.GetType().Name);
