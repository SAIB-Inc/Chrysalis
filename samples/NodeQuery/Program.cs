// Asks a node for its tip over the local state query: the slot and the hash of its newest block.
using Chrysalis.Network.Cbor.LocalStateQuery;

if (args.Length != 1)
{
    Console.WriteLine("usage: NodeQuery <node socket path>");
    return 0;
}

await using NodeClient client = await NodeClient.ConnectAsync(args[0], NetworkType.Preprod);
await using LedgerSnapshot snapshot = await client.LocalStateQuery.AcquireSnapshotAsync();
LedgerTipResponse tip = await snapshot.GetTipAsync();

Console.WriteLine(tip.Point is SpecificPoint point ? $"tip slot {point.Slot} hash {point.Hash}" : "tip is the origin");
return 0;
