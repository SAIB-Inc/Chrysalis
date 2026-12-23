using System.IO.Pipelines;
using Chrysalis.Network.Core;

namespace Chrysalis.Network.Tests;

// An in-memory bearer of two pipes: a test writes to Incoming what the plexer reads and reads from Outgoing what the plexer writes.
// wrapIncoming decorates the reader the plexer sees; writer replaces the writer of the outgoing pipe.
internal sealed class PipePairBearer(PipeOptions? outgoingOptions = null, Func<PipeReader, PipeReader>? wrapIncoming = null, PipeWriter? writer = null) : IBearer
{
    private readonly Pipe _incoming = new();
    private readonly Pipe _outgoing = new(outgoingOptions ?? PipeOptions.Default);
    private PipeReader? _reader;

    public PipeReader Reader => _reader ??= wrapIncoming?.Invoke(_incoming.Reader) ?? _incoming.Reader;
    public PipeWriter Writer => writer ?? _outgoing.Writer;
    internal PipeWriter Incoming => _incoming.Writer;
    internal PipeReader Outgoing => _outgoing.Reader;

    public void Dispose()
    {
        _incoming.Reader.Complete();
        _incoming.Writer.Complete();
        _outgoing.Reader.Complete();
        _outgoing.Writer.Complete();
    }
}
