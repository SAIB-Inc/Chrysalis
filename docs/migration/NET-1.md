# Receive queues and byte budgets

Each mini-protocol now has its own receive queue on each side of the connection, and each queue has a byte budget: how many bytes of unread messages may wait in it. Each queued item, the messages one segment completed, counts 64 bytes more for its bookkeeping. The figures are the Cardano node's own limits for what it receives, except ChainSync on a node-to-client connection, where the node allows up to 4 GiB and Chrysalis uses BlockFetch's figure, since both carry whole blocks:

| Mini-protocol | Budget in bytes |
|---|---|
| ChainSync, node-to-node | 462,000 |
| ChainSync, node-to-client | 23,068,694 |
| BlockFetch | 23,068,694 |
| TxSubmission | 721,424 |
| KeepAlive | 1,408 |
| PeerSharing, Handshake | 5,760 |
| LocalStateQuery, LocalTxSubmission, LocalTxMonitor | none; one reply is owed at a time |

When a queue reaches its budget, the connection stops reading from the network until that queue's reader takes a message. Nothing is dropped, and a slow reader still receives everything: a long FetchRangeAsync range read more slowly than it arrives completes. While no reply is awaited, the connection waits for the reader as long as that takes. Before, reading stopped once any one queue held 64 segments, however small, so 64 small unread ChainSync messages could hold up BlockFetch and keep-alive.

The connection ends with an IngressOverrunException, the inner exception of the ConnectionClosedException its calls throw, in two cases: a queue stays at its budget until a reply's time limit passes (the 60-second keep-alive limit on a node-to-node connection, ReplyTimeLimit on a node-to-client one). Before, that case ended with the ReplyTimeoutException of the reply that was waiting; code that looks for a TimeoutException inside the ConnectionClosedException now finds IngressOverrunException there. PeerClient.GetKeepAliveException() returns null in that case, because the keep-alive did not fail: the results were not read. In the other case, the peer sends more than the budget while nothing is queued that a read could free, as a single message larger than the budget does. For Handshake, node-to-node ChainSync, TxSubmission, KeepAlive and PeerSharing, this is now what an over-long message ends with; before, each ended with InvalidDataException at 2,500,000 bytes, as BlockFetch still does. The exception names the protocol, the side, the unread bytes and the budget, and in the first case how long the queue waited. Read each protocol's results as they arrive, or ask for less at a time: a shorter BlockFetch range, or fewer pipelined ChainSync requests.
Each queued item, the whole messages one segment completed, counts its bytes plus 64 against the budget, and a message still arriving counts its bytes; IngressOverrunException.Queued reports that total.

Raw readers no longer receive empty items. Before, a reader from Demuxer.Subscribe or AgentChannel.ReadSegmentAsync got one item per segment, empty when the segment completed no message, and the empty items counted toward the 64-segment stop, so a large node-to-client reply that arrived before it was read could stop the connection. Now each item holds the whole messages one segment completed, and a segment that completes none yields no item.

Demuxer.Subscribe(ProtocolType) now subscribes the initiator side only. Before, its reader received the protocol's segments of both sides. To read the responder side, call Subscribe(protocol, ProtocolMode.Responder). A segment for a side with no subscriber ends the connection. A node starts its own side only on a connection negotiated as initiator-and-responder; the version tables Chrysalis ships declare initiator-only.
Before, a segment for a side with no subscriber was skipped in silence.

Bytes 0-3 of every segment header Chrysalis sends now carry the low 32 bits of a microsecond clock, read when the segment is written; the value wraps about every 71.6 minutes. Before, they carried milliseconds, stopping at their maximum after 49.7 days, and pre-encoded segments kept the bytes they were given, zero for pipelined ChainSync requests. WriteRawSegmentAsync, WriteBatchRawSegmentsAsync and the ChannelBuffer methods that call them, SendPreEncodedSegmentAsync and SendPreEncodedSegmentBatchAsync, now send the current time in these four bytes; the buffer passed in is not changed. No payload byte changes.
