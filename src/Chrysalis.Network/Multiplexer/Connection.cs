using System.Diagnostics;
using System.IO.Pipelines;
using Chrysalis.Network.Core;

namespace Chrysalis.Network.Multiplexer;

/// <summary>The first end, reader release, and serialized bearer disposal. Never completes Reader.</summary>
internal sealed class Connection(IBearer? bearer, SemaphoreSlim? writeLock = null)
{
    internal Lock Gate { get; } = new();
    internal SemaphoreSlim WriteLock { get; } = writeLock ?? new(1, 1);
    private readonly long _startTime = Stopwatch.GetTimestamp();
    internal uint TransmissionTime => (uint)(Stopwatch.GetElapsedTime(_startTime).Ticks / TimeSpan.TicksPerMicrosecond); // Wraps about every 71.6 minutes.

    internal TaskCompletionSource ReaderReleased { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Action? EndRequested { get; set; }
    internal Func<Exception?>? Overrun { get; set; } // The demuxer's answer: the overrun that stopped it, if any.
    internal TimeProvider Clock { get; set; } = TimeProvider.System; // Runs the reply limits and times the demuxer's stops. Tests replace it.
    internal bool Ended => _completion.Task.IsCompleted;
    internal Exception? Cause { get; private set; }
    private int _dispose;
    private readonly TaskCompletionSource _endSettled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _bearerDisposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Completes when <see cref="DisposeBearer"/> has disposed the bearer.</summary>
    internal Task BearerDisposed => _bearerDisposed.Task;
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Completes on a local end or faults with <see cref="ConnectionClosedException"/> on a peer close or fault.</summary>
    internal Task Completion => _completion.Task;

    internal static bool IsLocal(Exception? cause) => cause is ObjectDisposedException or OperationCanceledException;

    internal void End(Exception? cause)
    {
        lock (Gate)
        {
            if (Ended) { return; }
            Cause = cause;
            SetCompletion(cause);
        }
        // No bearer call or continuation under Gate. CancelPendingFlush also cancels the next
        // flush, covering a writer between its connection check and its first flush.
        try
        {
            try { bearer?.Writer.CancelPendingFlush(); }
            catch (ObjectDisposedException) { /* A completed stream writer has no flush left to cancel. */ }
            finally { EndRequested?.Invoke(); }
        }
        finally { _ = _endSettled.TrySetResult(); }
    }

    internal void ThrowIfEnded()
    {
        if (Ended) { throw new ConnectionClosedException(Cause); }
    }

    internal void CheckFlush(FlushResult result)
    {
        ThrowIfEnded();
        if (result.IsCanceled || result.IsCompleted)
        {
            throw FailSend(new IOException(result.IsCanceled ? "The bearer flush was canceled." : "The bearer writer completed."));
        }
    }

    private void SetCompletion(Exception? cause)
    {
        if (IsLocal(cause))
        {
            _ = _completion.TrySetResult();
        }
        else
        {
            _ = _completion.TrySetException(new ConnectionClosedException(cause));
            // Mark the fault observed so an unawaited Completion never raises UnobservedTaskException.
            _ = _completion.Task.Exception;
        }
    }

    internal void TryEnd(Exception? cause)
    {
        try { End(cause); }
        catch (Exception)
        {
            // End published the cause and Completion before cleanup and still notifies the reader and settles the end.
            // A secondary cleanup error must not escape a callback or replace the published cause.
        }
    }

    internal ConnectionClosedException FailSend(Exception cause)
    {
        TryEnd(cause);
        return new ConnectionClosedException(Cause);
    }

    internal void DisposeBearer()
    {
        if (Interlocked.Exchange(ref _dispose, 1) != 0) { return; }
        End(new ObjectDisposedException(nameof(Plexer)));
        _ = DisposeBearerAsync();
    }

    private async Task DisposeBearerAsync()
    {
        try
        {
            // A concurrent end may still be canceling a bearer operation after the reader exits.
            // Its transport calls must finish too before the bearer can be disposed.
            await _endSettled.Task.ConfigureAwait(false);
            await ReaderReleased.Task.ConfigureAwait(false);
            await WriteLock.WaitAsync().ConfigureAwait(false);
            try { bearer?.Dispose(); }
            finally { _ = WriteLock.Release(); }
        }
        finally { _ = _bearerDisposed.TrySetResult(); }
    }
}
