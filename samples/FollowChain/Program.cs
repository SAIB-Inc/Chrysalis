// Follows a node's chain from its origin and prints the first five events: blocks added and rollbacks.
using Chrysalis.Network.Following;

if (args.Length != 1)
{
    Console.WriteLine("usage: FollowChain <node socket path>");
    return 0;
}

await using NodeClient client = await NodeClient.ConnectAsync(args[0], NetworkType.Preprod);
int events = 0;
await foreach (ChainEvent chainEvent in client.Follow(Point.Origin))
{
    Console.WriteLine(chainEvent switch
    {
        RollForward forward => $"forward  slot {forward.Block.Slot} hash {forward.Block.Hash}",
        RollBackward backward => $"backward {backward.Point}",
        _ => "unknown event"
    });

    if (++events == 5)
    {
        break;
    }
}

return 0;
