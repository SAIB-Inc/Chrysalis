using Chrysalis.Codec.Types;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec;
using Google.Protobuf;
using Grpc.Core;
using Utxorpc.V1Beta.Submit;
using Xunit;

namespace Chrysalis.Tx.Providers.UtxoRpcTests;

/// <summary>Exercises exact transaction submission and rejection without retries.</summary>
public sealed class SubmitTests
{
    /// <summary>The server receives the transaction bytes unchanged and returns lower-case hex.</summary>
    /// <returns>A task for submission.</returns>
    [Fact]
    public async Task SendsTheSerializedTransactionOnce()
    {
        Transaction tx = TestData.Transaction();
        byte[] expected = CborSerializer.Serialize(tx);
        await using FakeUtxoRpc fake = await FakeUtxoRpc.StartAsync();
        fake.Submit.Handler = (request, _) =>
        {
            Assert.True(expected.AsSpan().SequenceEqual(request.Tx.Raw.Span));
            return Task.FromResult(new SubmitTxResponse { Ref = ByteString.CopyFrom(Convert.FromHexString(new string('A', 64))) });
        };
        using UtxoRpc provider = new(fake.Endpoint, NetworkType.Preprod);
        Assert.Equal(new string('a', 64), (await provider.SubmitTransactionAsync(tx, TestContext.Current.CancellationToken)).ToString());
        Assert.Equal(1, fake.RequestCount);
    }

    /// <summary>A rejected submission retains status and server detail without sending again.</summary>
    /// <returns>A task for rejection.</returns>
    [Fact]
    public async Task NeverRetriesRejectedSubmission()
    {
        await using FakeUtxoRpc fake = await FakeUtxoRpc.StartAsync();
        fake.Submit.Handler = (_, _) => throw new RpcException(new Status(StatusCode.InvalidArgument, "submission rejected"));
        using UtxoRpc provider = new(fake.Endpoint, NetworkType.Preprod);
        UtxoRpcException error = await Assert.ThrowsAsync<UtxoRpcException>(() => provider.SubmitTransactionAsync(TestData.Transaction(), CancellationToken.None));
        Assert.Equal(StatusCode.InvalidArgument, error.StatusCode);
        Assert.Equal("SubmitTx failed: InvalidArgument: submission rejected", error.Message);
        Assert.Equal("submission rejected", error.Detail);
        Assert.Equal(1, fake.RequestCount);
    }

    /// <summary>An unavailable server's reason comes before the note that the transaction may have been accepted.</summary>
    /// <returns>A task for the message order.</returns>
    [Fact]
    public async Task UnavailableSubmissionShowsReasonBeforeUnknownOutcome()
    {
        await using FakeUtxoRpc fake = await FakeUtxoRpc.StartAsync();
        fake.Submit.Handler = (_, _) => throw new RpcException(new Status(StatusCode.Unavailable, "busy"));
        using UtxoRpc provider = new(fake.Endpoint, NetworkType.Preprod);
        UtxoRpcException error = await Assert.ThrowsAsync<UtxoRpcException>(() => provider.SubmitTransactionAsync(TestData.Transaction(), TestContext.Current.CancellationToken));
        Assert.Equal("SubmitTx failed: Unavailable: busy; the transaction may have been accepted", error.Message);
    }

    /// <summary>A failed submission says the transaction may have been accepted unless the server clearly refused it: a reset stream, a reply without a status or a proxy's error can come after the node took it.</summary>
    /// <param name="status">The status the server answers with.</param>
    /// <param name="marked">Whether the message says that the transaction may have been accepted.</param>
    /// <returns>A task for the message.</returns>
    [Theory]
    [InlineData(StatusCode.Cancelled, true)]
    [InlineData(StatusCode.Unknown, true)]
    [InlineData(StatusCode.InvalidArgument, false)]
    [InlineData(StatusCode.DeadlineExceeded, true)]
    [InlineData(StatusCode.NotFound, true)]
    [InlineData(StatusCode.AlreadyExists, true)]
    [InlineData(StatusCode.PermissionDenied, false)]
    [InlineData(StatusCode.ResourceExhausted, false)]
    [InlineData(StatusCode.FailedPrecondition, false)]
    [InlineData(StatusCode.Aborted, true)]
    [InlineData(StatusCode.OutOfRange, true)]
    [InlineData(StatusCode.Unimplemented, false)]
    [InlineData(StatusCode.Internal, true)]
    [InlineData(StatusCode.Unavailable, true)]
    [InlineData(StatusCode.DataLoss, true)]
    [InlineData(StatusCode.Unauthenticated, false)]
    public async Task FailedSubmissionHasAnUnknownOutcomeUnlessClearlyRefused(StatusCode status, bool marked)
    {
        await using FakeUtxoRpc fake = await FakeUtxoRpc.StartAsync();
        fake.Submit.Handler = (_, _) => throw new RpcException(new Status(status, "lost"));
        using UtxoRpc provider = new(fake.Endpoint, NetworkType.Preprod);
        UtxoRpcException error = await Assert.ThrowsAsync<UtxoRpcException>(() => provider.SubmitTransactionAsync(TestData.Transaction(), TestContext.Current.CancellationToken));
        string reason = $"SubmitTx failed: {status}: lost";
        Assert.Equal(marked ? reason + "; the transaction may have been accepted" : reason, error.Message);
        Assert.Equal(status, error.StatusCode);
        Assert.Equal(1, fake.RequestCount);
    }

    /// <summary>A short returned reference is unusable, not a transaction hash.</summary>
    /// <returns>A task for the response check.</returns>
    [Fact]
    public async Task RejectsShortSubmissionReference()
    {
        await using FakeUtxoRpc fake = await FakeUtxoRpc.StartAsync();
        fake.Submit.Handler = (_, _) => Task.FromResult(new SubmitTxResponse { Ref = ByteString.CopyFrom(new byte[31]) });
        using UtxoRpc provider = new(fake.Endpoint, NetworkType.Preprod);
        UtxoRpcException error = await Assert.ThrowsAsync<UtxoRpcException>(() => provider.SubmitTransactionAsync(TestData.Transaction(), TestContext.Current.CancellationToken));
        Assert.Null(error.StatusCode);
        Assert.Null(error.InnerException);
    }

    /// <summary>A reference that is not 32 bytes is unusable, and the server may still have accepted the transaction.</summary>
    /// <param name="length">The number of bytes in the reference the server returns.</param>
    /// <returns>A task for the response check.</returns>
    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(33)]
    public async Task UnusableSubmissionReferenceHasAnUnknownOutcome(int length)
    {
        await using FakeUtxoRpc fake = await FakeUtxoRpc.StartAsync();
        fake.Submit.Handler = (_, _) => Task.FromResult(new SubmitTxResponse { Ref = ByteString.CopyFrom(new byte[length]) });
        using UtxoRpc provider = new(fake.Endpoint, NetworkType.Preprod);
        UtxoRpcException error = await Assert.ThrowsAsync<UtxoRpcException>(() => provider.SubmitTransactionAsync(TestData.Transaction(), TestContext.Current.CancellationToken));
        Assert.Equal("SubmitTx: The submitted transaction ref must be 32 bytes; the transaction may have been accepted", error.Message);
        Assert.Null(error.StatusCode);
        Assert.False(error.IsTransient);
        Assert.Empty(error.Detail);
        Assert.Null(error.InnerException);
        Assert.Equal(1, fake.RequestCount);
    }

    /// <summary>A submission never resumes on the caller's synchronization context.</summary>
    /// <returns>A task for the accepted submission.</returns>
    [Fact]
    public async Task SubmissionNeverResumesOnTheCallersContext()
    {
        TaskCompletionSource answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using FakeUtxoRpc fake = await FakeUtxoRpc.StartAsync();
        fake.Submit.Handler = async (_, context) =>
        {
            await answer.Task.WaitAsync(context.CancellationToken);
            return new SubmitTxResponse { Ref = ByteString.CopyFrom(Convert.FromHexString(new string('A', 64))) };
        };
        using UtxoRpc provider = new(fake.Endpoint, NetworkType.Preprod);
        using CancellationTokenSource caller = new();
        Transaction tx = TestData.Transaction();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new CancelOnResume(caller));
        Task<TxId> submission = provider.SubmitTransactionAsync(tx, caller.Token);
        SynchronizationContext.SetSynchronizationContext(previous);
        answer.SetResult();
        Assert.Equal(new string('a', 64), (await submission.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None)).ToString());
        Assert.False(caller.IsCancellationRequested);
        Assert.Equal(1, fake.RequestCount);
    }

    // Cancels the caller as soon as anything resumes on its context.
    private sealed class CancelOnResume(CancellationTokenSource caller) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => base.Post(_ => { caller.Cancel(); d(state); }, null);
    }
}
