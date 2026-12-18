using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Network.Cbor.Common;

namespace Chrysalis.Network.Following;

/// <summary>One step of a followed chain: a <see cref="RollForward"/> or a <see cref="RollBackward"/>.</summary>
public closed record ChainEvent;

/// <summary>The chain grew by one block.</summary>
/// <param name="Block">The block.</param>
/// <param name="Tip">The node's tip when it announced the block.</param>
public sealed record RollForward(Block Block, Tip Tip) : ChainEvent;

/// <summary>The chain went back to an earlier point: the blocks after it are no longer on the chain.</summary>
/// <param name="Point">The point the chain continues from.</param>
/// <param name="Tip">The node's tip when it announced the rollback.</param>
public sealed record RollBackward(Point Point, Tip Tip) : ChainEvent;
