using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Chrysalis.Network.Core;

namespace Chrysalis.Network.Multiplexer;

/// <summary>
/// Represents a bidirectional communication channel for a specific protocol.
/// </summary>
/// <remarks>
/// Read path consumes queue items: Demuxer/Plexer items hold complete messages; caller-made items follow their producer.
/// Caller-made channels must not change an item after queuing it: received messages may keep slices of it.
/// All sends serialize on the bearer write lock and flush the bearer directly.
/// </remarks>
public sealed class AgentChannel
{
    internal const int MaxRawBatchBytes = ProtocolConstants.SegmentHeaderSize + ProtocolConstants.MaxSegmentPayloadLength;
    private static readonly ConditionalWeakTable<SemaphoreSlim, Connection> StandaloneConnections = [];
    private readonly PipeWriter _bearerWriter;
    private readonly ChannelReader<ReadOnlyMemory<byte>> _demuxReader;
    private readonly Connection _connection;
    internal bool WholeMessages { get; init; }
    internal bool IsResponder { get; }

    /// <summary>
    /// Creates a channel with a caller-owned writer and reader. Channels for the same bearer must
    /// share its write lock (and thereby share their send state). The caller owns transport disposal.
    /// A send fault is permanent for the lock; use a new lock for a new bearer.
    /// </summary>
    public AgentChannel(ProtocolType protocolId, PipeWriter bearerWriter,
        ChannelReader<ReadOnlyMemory<byte>> demuxReader, SemaphoreSlim bearerWriteLock, ProtocolMode mode = ProtocolMode.Initiator)
        : this(protocolId, bearerWriter, demuxReader,
            GetStandaloneConnection(bearerWriter, demuxReader, bearerWriteLock), mode) => WholeMessages = false;

    private static Connection GetStandaloneConnection(PipeWriter bearerWriter,
        ChannelReader<ReadOnlyMemory<byte>> demuxReader, SemaphoreSlim bearerWriteLock)
    {
        ArgumentNullException.ThrowIfNull(bearerWriter);
        ArgumentNullException.ThrowIfNull(demuxReader);
        ArgumentNullException.ThrowIfNull(bearerWriteLock);
        return StandaloneConnections.GetValue(bearerWriteLock, static gate => new Connection(null, gate));
    }

    internal AgentChannel(ProtocolType protocolId, PipeWriter bearerWriter,
        ChannelReader<ReadOnlyMemory<byte>> demuxReader, Connection connection, ProtocolMode mode)
    {
        ProtocolId = protocolId;
        _bearerWriter = bearerWriter;
        _demuxReader = demuxReader;
        _connection = connection;
        IsResponder = mode == ProtocolMode.Responder;
        WholeMessages = true;
    }

    /// <summary>
    /// Frames one payload as segments of at most <see cref="ProtocolConstants.SendSegmentPayloadLength"/> bytes
    /// and writes them to the bearer in one commit and one flush; an empty payload writes no segment.
    /// </summary>
    /// <remarks>
    /// Caller cancellation is honored while waiting for the write permit and immediately before the commit,
    /// so a cancelled send writes none or all of the payload. After the commit, the flush is not cancellable
    /// by the caller. A failed flush ends the connection and does not guarantee that committed bytes were not delivered.
    /// </remarks>
    public Task EnqueueChunkAsync(ReadOnlySequence<byte> chunk, CancellationToken cancellationToken = default) =>
        SendAsync(chunk, default, null, cancellationToken);

    /// <summary>
    /// Writes a pre-encoded segment, with its header's transmission time (bytes 0-3) set to the time of the write.
    /// Caller cancellation is honored up to the write, not during the flush. A buffer shorter than a segment header is written unchanged.
    /// </summary>
    public Task WriteRawSegmentAsync(ReadOnlyMemory<byte> preEncodedSegment, CancellationToken cancellationToken = default) =>
        SendAsync(default, preEncodedSegment, 1, cancellationToken);

    /// <summary>
    /// Writes N copies of a pre-encoded segment in a single lock acquisition and flush, with each header's
    /// transmission time (bytes 0-3) set to the time of the write. After the first write, caller cancellation no
    /// longer interrupts the batch; connection end can stop it. A buffer shorter than a segment header is written unchanged.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The batch exceeds 65,543 bytes including headers (the size of one maximum-size wire segment).
    /// No bytes are committed.
    /// </exception>
    public Task WriteBatchRawSegmentsAsync(ReadOnlyMemory<byte> preEncodedSegment, int count, CancellationToken cancellationToken = default) =>
        SendAsync(default, preEncodedSegment, count, cancellationToken, isBatch: true);

    private async Task SendAsync(ReadOnlySequence<byte> chunk, ReadOnlyMemory<byte> raw, int? count,
        CancellationToken cancellationToken, bool isBatch = false)
    {
        _connection.ThrowIfEnded();
        cancellationToken.ThrowIfCancellationRequested();
        if (isBatch && ((long)raw.Length * count.GetValueOrDefault()) > MaxRawBatchBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, $"The raw batch exceeds {MaxRawBatchBytes} bytes.");
        }

        await _connection.WriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _connection.ThrowIfEnded();
            cancellationToken.ThrowIfCancellationRequested();
            if (count is int copies) { CommitRaw(raw, copies); }
            else { CommitMuxed(chunk, cancellationToken); }

            FlushResult result;
            try { result = await _bearerWriter.FlushAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (Exception cause) { throw _connection.FailSend(cause); }
            _connection.CheckFlush(result);
        }
        finally
        {
            _ = _connection.WriteLock.Release();
        }
    }

    private void CommitRaw(ReadOnlyMemory<byte> raw, int copies)
    {
        if (copies <= 0 || raw.IsEmpty) { return; }
        ReadOnlySpan<byte> segment = raw.Span;
        uint time = _connection.TransmissionTime;
        for (int i = 0; i < copies; i++)
        {
            _connection.ThrowIfEnded();
            try
            {
                Span<byte> frame = _bearerWriter.GetSpan(segment.Length);
                segment.CopyTo(frame);
                if (segment.Length >= ProtocolConstants.SegmentHeaderSize) { BinaryPrimitives.WriteUInt32BigEndian(frame, time); }
                _bearerWriter.Advance(segment.Length);
            }
            catch (Exception cause) { throw _connection.FailSend(cause); }
        }
    }

    private void CommitMuxed(ReadOnlySequence<byte> chunk, CancellationToken cancellationToken)
    {
        int segments = (int)((chunk.Length + ProtocolConstants.SendSegmentPayloadLength - 1) / ProtocolConstants.SendSegmentPayloadLength);
        int size = checked((int)chunk.Length + (segments * ProtocolConstants.SegmentHeaderSize));
        Span<byte> frame;
        try { frame = _bearerWriter.GetSpan(size); }
        catch (Exception cause) { throw _connection.FailSend(cause); }

        // One timestamp for the whole message, as the node stamps every segment of one write alike.
        uint time = _connection.TransmissionTime;
        ReadOnlySequence<byte> rest = chunk;
        while (!rest.IsEmpty)
        {
            ReadOnlySequence<byte> part = rest.Slice(0, Math.Min(ProtocolConstants.SendSegmentPayloadLength, rest.Length));
            MuxSegmentCodec.WriteHeader(frame, time, ProtocolId, (ushort)part.Length, IsResponder);
            // A caller's memory can throw on access. Do not end the connection or advance the writer.
            part.CopyTo(frame[ProtocolConstants.SegmentHeaderSize..]);
            frame = frame[(ProtocolConstants.SegmentHeaderSize + (int)part.Length)..];
            rest = rest.Slice(part.End);
        }
        cancellationToken.ThrowIfCancellationRequested();
        try { _bearerWriter.Advance(size); }
        catch (Exception cause) { throw _connection.FailSend(cause); }
    }

    /// <summary>
    /// Reads the next queue item from this protocol channel.
    /// </summary>
    /// <remarks>Demuxer/Plexer items contain the whole messages one segment completed.
    /// Caller-provided readers define their own items and completion exceptions; this method forwards them unchanged.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<ReadOnlyMemory<byte>> ReadSegmentAsync(CancellationToken cancellationToken = default) => _demuxReader.ReadAsync(cancellationToken);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ValueTask<ReadOnlyMemory<byte>> ReadMessageAsync(CancellationToken cancellationToken = default) => _demuxReader is ProtocolQueue queue ? queue.ReadNonEmptyAsync(cancellationToken) : _demuxReader.ReadAsync(cancellationToken);

    /// <summary>Ends this channel's connection with the given cause without throwing secondary cleanup errors. The first end wins.</summary>
    internal void End(Exception cause) => _connection.TryEnd(cause);

    internal void ThrowIfEnded() => _connection.ThrowIfEnded();
    internal TimeProvider Clock { get => _connection.Clock; set => _connection.Clock = value; }
    internal Exception? Overrun() => _connection.Overrun?.Invoke();

    /// <summary>
    /// Gets the protocol ID for this channel.
    /// </summary>
    public ProtocolType ProtocolId { get; }
}
