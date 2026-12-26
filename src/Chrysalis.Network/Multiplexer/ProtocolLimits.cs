using Chrysalis.Network.Core;

namespace Chrysalis.Network.Multiplexer;

internal static class ProtocolLimits
{
    // The node's own limits for what it receives. Node-to-client ChainSync carries whole blocks, so it takes BlockFetch's figure.
    private const int HeaderBudget = 462_000;
    private const int BlockBudget = 23_068_694;
    private const int TransactionBudget = 721_424;
    private const int KeepAliveBudget = 1_408;
    private const int SmallReplyBudget = 5_760;

    internal static int? Get(ProtocolType protocol) => protocol switch
    {
        ProtocolType.Handshake or ProtocolType.NodeChainSync or ProtocolType.BlockFetch or
        ProtocolType.TxSubmission or ProtocolType.KeepAlive or ProtocolType.PeerSharing or ProtocolType.LeiosFetch => 2_500_000,
        ProtocolType.ClientChainSync or ProtocolType.LocalTxSubmission or ProtocolType.LocalStateQuery or ProtocolType.LocalTxMonitor => null,
        _ => throw new ArgumentOutOfRangeException(nameof(protocol))
    };

    /// <summary>The unread bytes a protocol's queue may hold on each side before reading stops. LocalStateQuery, LocalTxSubmission and LocalTxMonitor take int.MaxValue: one reply is owed at a time.</summary>
    internal static int Budget(ProtocolType protocol) => protocol switch
    {
        ProtocolType.NodeChainSync => HeaderBudget,
        ProtocolType.BlockFetch or ProtocolType.ClientChainSync or ProtocolType.LeiosFetch => BlockBudget,
        ProtocolType.TxSubmission => TransactionBudget,
        ProtocolType.KeepAlive => KeepAliveBudget,
        ProtocolType.PeerSharing or ProtocolType.Handshake => SmallReplyBudget,
        ProtocolType.LocalStateQuery or ProtocolType.LocalTxSubmission or ProtocolType.LocalTxMonitor => int.MaxValue,
        _ => throw new ArgumentOutOfRangeException(nameof(protocol))
    };
}
