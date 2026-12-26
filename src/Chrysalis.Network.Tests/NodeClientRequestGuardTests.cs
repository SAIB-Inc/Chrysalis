using System.IO.Pipelines;
using Chrysalis.Network.Cbor.Handshake;
using Chrysalis.Network.Cbor.LocalTxMonitor;
using Chrysalis.Network.Cbor.LocalTxSubmit;
using Chrysalis.Network.Core;
using Chrysalis.Network.MiniProtocols;
using Chrysalis.Network.Multiplexer;
using Xunit;
using static Chrysalis.Network.Tests.ReplyLimitTests;

namespace Chrysalis.Network.Tests;

public sealed class NodeClientRequestGuardTests
{
    // [1, version, [magic, true, 0, false]], as in WireVersionEqualityTests, varying version or magic: 16 is inside the offer, 17 outside.
    [Theory]
    [InlineData("83011184182af500f4", false)]
    [InlineData("83010e84182bf500f4", false)]
    [InlineData("83010b84182af500f4", true)]
    [InlineData("83010f84182af500f4", true)]
    [InlineData("83011084182af500f4", true)]
    public async Task APeerAcceptOutsideTheOfferFailsTheStart(string accept, bool taken)
    {
        using SendBearer bearer = new();
        PeerClient client = PeerClient.CreateFromBearer(bearer);
        client.Replies.Clock = new ManualClock();
        Task? start = null;
        try
        {
            start = client.StartAsync(42, TimeSpan.FromHours(1), CancellationToken.None);
            await PeerWire.ReplyAsync(bearer, ProtocolType.Handshake, Convert.FromHexString(accept));
            if (taken)
            {
                await start.WaitAsync(PeerWire.Deadline, CancellationToken.None);
                Assert.Equal(Convert.FromHexString(accept)[2], client.NegotiatedVersion?.Value);
            }
            else
            {
                _ = await Assert.ThrowsAsync<InvalidOperationException>(() => start.WaitAsync(PeerWire.Deadline, CancellationToken.None));
                Assert.Null(client.NegotiatedVersion);
                Assert.False(client.IsKeepAliveRunning);
                _ = await Assert.ThrowsAsync<ConnectionClosedException>(() => client.ChainSync.DoneAsync(CancellationToken.None));
            }
        }
        finally
        {
            await client.DisposeAsync();
            await ObserveAsync(start);
        }
    }

    [Theory]
    [InlineData("query acquire", false)]
    [InlineData("query result", true)]
    [InlineData("query result with minimum", true)]
    [InlineData("monitor acquire", false)]
    [InlineData("monitor acquire", true)]
    [InlineData("monitor next-tx", true)]
    [InlineData("monitor has-tx", true)]
    [InlineData("monitor sizes", true)]
    [InlineData("monitor measures", true)]
    [InlineData("submit", false)]
    public async Task ARequestIsRefusedWhileAnEarlierReplyIsOwed(string call, bool held)
    {
        ArgumentNullException.ThrowIfNull(call);
        using SendBearer bearer = new();
        NodeClient client = await StartedNodeAsync(bearer, new ManualClock(), CancellationToken.None);
        using CancellationTokenSource cancel = new();
        Task? first = null, next = null, witness = null;
        try
        {
            if (held)
            {
                await HoldStateAsync(bearer, client, call.StartsWith("query ", StringComparison.Ordinal));
            }
            int before = bearer.Output.Bytes.Length;
            first = StartRequestAsync(cancel.Token);
            int written = bearer.Output.Bytes.Length;
            Assert.True(written > before);
            await cancel.CancelAsync();
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(PeerWire.Deadline, CancellationToken.None));
            next = StartRequestAsync(CancellationToken.None);
            Assert.True(next.IsFaulted, "A second request did not fault while the cancelled request's reply was still owed.");
            _ = await Assert.ThrowsAsync<InvalidOperationException>(() => next);
            Assert.Equal(written, bearer.Output.Bytes.Length);
            Assert.True(client.IsConnected);

            if (call == "submit")
            {
                Task<LocalTxMonitorMessage> acquire = client.LocalTxMonitor.AcquireAsync(CancellationToken.None);
                witness = acquire;
                await PeerWire.ReplyAsync(bearer, ProtocolType.LocalTxMonitor, MonitorAcquired);
                _ = Assert.IsType<Acquired>(await acquire.WaitAsync(PeerWire.Deadline, CancellationToken.None));
            }
            else
            {
                Task<LocalTxSubmissionMessage> submit = client.LocalTxSubmit.SubmitTxAsync(Transaction, CancellationToken.None);
                witness = submit;
                await AcceptSubmitAsync(bearer, submit);
            }
            if (call == "query acquire")
            {
                await client.DisposeAsync();
                _ = await Assert.ThrowsAsync<ConnectionClosedException>(() => Request(client, "query result", CancellationToken.None));
            }
        }
        finally
        {
            await client.DisposeAsync();
            await ObserveAsync(first, next, witness);
        }

        async Task StartRequestAsync(CancellationToken token) => await Request(client, call, token);
    }

    [Fact]
    public async Task ACancelledSubmitsReplyIsNotTakenByTheNextSubmit()
    {
        using SendBearer bearer = new();
        NodeClient client = await StartedNodeAsync(bearer, new ManualClock(), CancellationToken.None);
        using CancellationTokenSource cancel = new();
        Task? first = null, next = null;
        try
        {
            first = client.LocalTxSubmit.SubmitTxAsync(Transaction, cancel.Token);
            await cancel.CancelAsync();
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(PeerWire.Deadline, CancellationToken.None));
            await PeerWire.ReplyAsync(bearer, ProtocolType.LocalTxSubmission, Convert.FromHexString("8101"));
            next = client.LocalTxSubmit.SubmitTxAsync(Transaction, CancellationToken.None);
            _ = await Assert.ThrowsAsync<InvalidOperationException>(() => next.WaitAsync(PeerWire.Deadline, CancellationToken.None));
        }
        finally
        {
            await client.DisposeAsync();
            await ObserveAsync(first, next);
        }
    }

    [Fact]
    public async Task ARequestWhileAnotherWaitsIsRefusedBeforeItIsWritten()
    {
        using SendBearer bearer = new();
        NodeClient client = await StartedNodeAsync(bearer, new ManualClock(), CancellationToken.None);
        TaskCompletionSource<FlushResult>? parked = null;
        Task? first = null, second = null, third = null, fourth = null;
        try
        {
            await HoldStateAsync(bearer, client, query: false);
            parked = DirectSendShutdownTests.ParkFlush(bearer.Output);
            int before = bearer.Output.Bytes.Length;
            Task<LocalTxMonitorMessage> sending = client.LocalTxMonitor.GetMeasuresAsync(CancellationToken.None);
            first = sending;
            int sent = bearer.Output.Bytes.Length;
            Assert.True(sent > before);
            Assert.False(sending.IsCompleted);
            second = client.LocalTxMonitor.GetMeasuresAsync(CancellationToken.None);
            Assert.True(second.IsFaulted, "The second call did not fault while the first call's flush was parked.");
            _ = await Assert.ThrowsAsync<InvalidOperationException>(() => second);
            Assert.Equal(sent, bearer.Output.Bytes.Length);

            bearer.Output.AsyncFlush = null;
            parked.SetResult(default);
            // SYNTHETIC reply [12,0,{}], as in NegotiatedVersionGuardTests.
            byte[] measures = Convert.FromHexString("830c00a0");
            await PeerWire.ReplyAsync(bearer, ProtocolType.LocalTxMonitor, measures);
            _ = Assert.IsType<ReplyGetMeasures>(await sending.WaitAsync(PeerWire.Deadline, CancellationToken.None));

            Task<LocalTxMonitorMessage> receiving = client.LocalTxMonitor.GetMeasuresAsync(CancellationToken.None);
            third = receiving;
            Assert.False(receiving.IsCompleted);
            fourth = client.LocalTxMonitor.GetMeasuresAsync(CancellationToken.None);
            Assert.True(fourth.IsFaulted, "The fourth call did not fault while the third call waited for its reply.");
            _ = await Assert.ThrowsAsync<InvalidOperationException>(() => fourth);
            Assert.Equal(sent + (sent - before), bearer.Output.Bytes.Length);
            await PeerWire.ReplyAsync(bearer, ProtocolType.LocalTxMonitor, measures);
            _ = Assert.IsType<ReplyGetMeasures>(await receiving.WaitAsync(PeerWire.Deadline, CancellationToken.None));
        }
        finally
        {
            bearer.Output.AsyncFlush = null;
            _ = parked?.TrySetResult(default);
            await client.DisposeAsync();
            await ObserveAsync(first, second, third, fourth);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStateReleaseIsUnderTheReplyLimit(bool stalled)
    {
        using SendBearer bearer = new();
        ManualClock clock = new();
        NodeClient client = await StartedNodeAsync(bearer, clock, CancellationToken.None);
        TaskCompletionSource<FlushResult>? parked = null;
        Task<LedgerSnapshot>? acquire = null;
        Task? release = null;
        try
        {
            acquire = client.LocalStateQuery.AcquireSnapshotAsync(null, CancellationToken.None);
            await PeerWire.ReplyAsync(bearer, ProtocolType.LocalStateQuery, QueryAcquired);
            LedgerSnapshot snapshot = await acquire.WaitAsync(PeerWire.Deadline, CancellationToken.None);
            if (stalled) { parked = DirectSendShutdownTests.ParkFlush(bearer.Output); }
            int before = clock.Timers.Count;
            release = snapshot.DisposeAsync().AsTask();
            Assert.Equal(before + 1, clock.Timers.Count);
            ManualTimer timer = clock.Timers[^1];
            Assert.Equal(TimeSpan.FromSeconds(180), timer.Due);
            if (stalled)
            {
                Assert.False(release.IsCompleted);
                timer.Fire();
                await release.WaitAsync(PeerWire.Deadline, CancellationToken.None);
                Assert.Equal(ProtocolType.LocalStateQuery, Assert.IsType<ReplyTimeoutException>(client.ConnectionException).Protocol);
            }
            else
            {
                await release.WaitAsync(PeerWire.Deadline, CancellationToken.None);
                Assert.True(timer.Disposed);
                timer.Fire();
                Assert.True(client.IsConnected);
            }
        }
        finally
        {
            bearer.Output.AsyncFlush = null;
            _ = parked?.TrySetResult(default);
            await client.DisposeAsync();
            await ObserveAsync(acquire, release);
        }
    }

    [Fact]
    public void TcpBearerHasNoSynchronousConnect() =>
        Assert.Null(typeof(TcpBearer).GetMethod("Create", [typeof(string), typeof(int)]));

    [Fact]
    public void AHandshakeRefusalDerivesFromExceptionAlone() =>
        Assert.Equal(typeof(Exception), typeof(HandshakeRefusedException).BaseType);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACallCancelledBeforeItsRequestIsWrittenLeavesTheHandlerUsable(bool waiting)
    {
        using SendBearer bearer = new();
        NodeClient client = await StartedNodeAsync(bearer, new ManualClock(), CancellationToken.None);
        using CancellationTokenSource cancel = new();
        TaskCompletionSource<FlushResult>? parked = null;
        Task<LocalTxSubmissionMessage>? submit = null;
        Task<LocalTxMonitorMessage>? cancelled = null, acquire = null;
        try
        {
            if (waiting)
            {
                parked = DirectSendShutdownTests.ParkFlush(bearer.Output);
                submit = client.LocalTxSubmit.SubmitTxAsync(Transaction, CancellationToken.None);
                Assert.False(submit.IsCompleted);
            }
            else
            {
                await cancel.CancelAsync();
            }
            int before = bearer.Output.Bytes.Length;
            cancelled = client.LocalTxMonitor.AcquireAsync(cancel.Token);
            if (waiting)
            {
                Assert.False(cancelled.IsCompleted);
                await cancel.CancelAsync();
            }
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(PeerWire.Deadline, CancellationToken.None));
            Assert.Equal(before, bearer.Output.Bytes.Length);
            if (parked is not null)
            {
                bearer.Output.AsyncFlush = null;
                parked.SetResult(default);
                await AcceptSubmitAsync(bearer, submit!);
            }
            acquire = client.LocalTxMonitor.AcquireAsync(CancellationToken.None);
            await PeerWire.ReplyAsync(bearer, ProtocolType.LocalTxMonitor, MonitorAcquired);
            _ = Assert.IsType<Acquired>(await acquire.WaitAsync(PeerWire.Deadline, CancellationToken.None));
        }
        finally
        {
            bearer.Output.AsyncFlush = null;
            _ = parked?.TrySetResult(default);
            await client.DisposeAsync();
            await ObserveAsync(submit, cancelled, acquire);
        }
    }

    private static async Task HoldStateAsync(SendBearer bearer, NodeClient client, bool query)
    {
        Task acquire = Request(client, query ? "query acquire" : "monitor acquire", CancellationToken.None);
        try
        {
            await PeerWire.ReplyAsync(bearer, query ? ProtocolType.LocalStateQuery : ProtocolType.LocalTxMonitor, query ? QueryAcquired : MonitorAcquired);
            await acquire.WaitAsync(PeerWire.Deadline, CancellationToken.None);
        }
        catch
        {
            await client.DisposeAsync();
            await ObserveAsync(acquire);
            throw;
        }
    }

    private static async Task AcceptSubmitAsync(SendBearer bearer, Task<LocalTxSubmissionMessage> submit)
    {
        await PeerWire.ReplyAsync(bearer, ProtocolType.LocalTxSubmission, Convert.FromHexString("8101"));
        _ = Assert.IsType<AcceptTx>(await submit.WaitAsync(PeerWire.Deadline, CancellationToken.None));
    }

    private static async Task ObserveAsync(params Task?[] calls)
    {
        foreach (Task? call in calls)
        {
            if (call is not null) { _ = await Record.ExceptionAsync(() => call.WaitAsync(PeerWire.Deadline, CancellationToken.None)); }
        }
    }
}
