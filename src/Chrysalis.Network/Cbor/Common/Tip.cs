using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;

namespace Chrysalis.Network.Cbor.Common;

/// <summary>
/// Represents the current tip of the Cardano blockchain as reported by a node, containing a point and block number.
/// </summary>
/// <param name="Point">The point (slot and block hash) at the tip of the chain.</param>
/// <param name="BlockNumber">The block number at the tip of the chain. A chain-sync tip always carries it, 0 at
/// origin; it is null on the ledger-tip query result, which reports no block number.</param>
[CborSerializable]
[CborList]
public partial record Tip(
    [CborOrder(0)] Point Point,
    [CborOrder(1)] int? BlockNumber
) : CborRecord
{
    /// <summary>The tip's slot, or null at origin.</summary>
    public ulong? Slot => Point is SpecificPoint point ? point.Slot : null;
}
