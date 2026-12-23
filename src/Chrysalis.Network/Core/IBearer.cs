using System.IO.Pipelines;

namespace Chrysalis.Network.Core;

/// <summary>A bidirectional transport that reads and writes through pipes.</summary>
public interface IBearer : IDisposable
{
    /// <summary>
    /// Gets a <see cref="PipeReader"/> for consuming data from the underlying transport.
    /// </summary>
    /// <remarks>Reads must complete through the thread pool, not inline on a producer's thread
    /// (no PipeScheduler.Inline): protocol code may run on the thread completing a read.</remarks>
    PipeReader Reader { get; }

    /// <summary>
    /// Gets a <see cref="PipeWriter"/> for sending data to the underlying transport.
    /// </summary>
    PipeWriter Writer { get; }
}