using System.Text.RegularExpressions;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Network.Cbor.LocalTxSubmit;
using Chrysalis.Network.Core;
using Chrysalis.Network.MiniProtocols;
using Chrysalis.Network.Multiplexer;
using Xunit;

namespace Chrysalis.Network.Tests;

// The transaction and its id are the goldens of TxMonitorTests; the node-to-node ones hold the same bytes (ouroboros-consensus ea09ca5b,
// ouroboros-consensus-cardano/golden/cardano/CardanoNodeToNodeVersion2/GenTx_Conway and GenTxId_Conway).
// Framing from ouroboros-network cardano-diffusion-2.0.0.0, cardano-diffusion/protocols/cddl/specs/tx-submission2.cddl:19-34; the order of
// the peer's requests from its ouroboros-network/lib/Ouroboros/Network/TxSubmission/Inbound/V1.hs:246-255, :490-517 and Inbound/V2/State.hs:640-676.
public sealed class TxSubmissionTests
{
    private const string Init = "8106";
    private const string Offer = "82019f82" + TxMonitorTests.ConwayTxId + "13ff"; // 0x13: the golden transaction has 19 bytes
    private const string Body = "82039f" + TxMonitorTests.ConwayTx + "ff";
    private const string Nothing = "82019fff";
    private const string First = "8400f50003";
    private const string Poll = "8400f40003";
    private const string Done = "8400f50103";
    private const string Wanted = "82029f" + TxMonitorTests.ConwayTxId + "ff";
    private const string Other = "82029f820658200000000000000000000000000000000000000000000000000000000000000000ff";

    private static readonly EraTx Transaction = new(6, new CborEncodedValue(Convert.FromHexString(TxMonitorTests.ConwayTx[10..])));

    private static ProtocolReplay Peer(params string[] requests) => new(ProtocolType.TxSubmission, [.. requests.Select(Convert.FromHexString)]);

    [Theory]
    [InlineData(true, new[] { First, Wanted, Poll, Done }, new[] { Init, Offer, Body, Nothing })] // TxSubmissionLogicV1 polls after it asks for a body
    [InlineData(true, new[] { First, Wanted, Done }, new[] { Init, Offer, Body })]                // TxSubmissionLogicV2 does not
    [InlineData(false, new[] { First, Done }, new[] { Init, Offer })]                             // the peer has the transaction already
    public async Task APeerPullsTheTransaction(bool taken, string[] requests, string[] sent)
    {
        using ProtocolReplay replay = Peer(requests);
        TxSubmission submission = new(replay.Channel);
        Assert.Equal(taken, await submission.SubmitAsync(Transaction, TestContext.Current.CancellationToken));
        Assert.Equal(sent, replay.ReadSentPayloads().Select(Convert.ToHexStringLower));
    }

    [Fact]
    public async Task TheNextTransactionAnswersTheRequestThatIsOpen()
    {
        using ProtocolReplay replay = Peer(First, Wanted, Done, Done);
        TxSubmission submission = new(replay.Channel);
        await submission.StartAsync(TestContext.Current.CancellationToken);
        Assert.Equal(Init, Convert.ToHexStringLower(replay.ReadSentPayload()));
        Assert.True(await submission.SubmitAsync(Transaction, TestContext.Current.CancellationToken));
        await submission.StartAsync(TestContext.Current.CancellationToken);
        Assert.False(await submission.SubmitAsync(Transaction, TestContext.Current.CancellationToken));
        Assert.Equal([Offer, Body, Offer], replay.ReadSentPayloads().Select(Convert.ToHexStringLower));
    }

    [Fact]
    public async Task ACancelledWaitForThePeerIsTakenUpAgainAndAnAbandonedOfferIsNot()
    {
        using SendBearer bearer = new();
        await using PeerClient peer = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        await peer.TxSubmission.StartAsync(CancellationToken.None).WaitAsync(PeerWire.Deadline, CancellationToken.None); // the peer has asked nothing yet
        using CancellationTokenSource early = new();
        Task<bool> waiting = peer.TxSubmission.SubmitAsync(Transaction, early.Token);
        await early.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        await PeerWire.ReplyAsync(bearer, ProtocolType.TxSubmission, Convert.FromHexString(First));
        using CancellationTokenSource late = new();
        TaskCompletionSource offered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bearer.Output.OnAdvance = () => _ = offered.TrySetResult();
        Task<bool> submit = peer.TxSubmission.SubmitAsync(Transaction, late.Token);
        await offered.Task.WaitAsync(PeerWire.Deadline, CancellationToken.None);
        await late.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => submit);
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => peer.TxSubmission.SubmitAsync(Transaction, CancellationToken.None));

        string sent = Convert.ToHexStringLower(bearer.Output.Bytes);
        _ = Assert.Single(Regex.Matches(sent, "00040002" + Init)); // once, on protocol 4 as the initiator
        Assert.EndsWith("0004002a" + Offer, sent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Poll)]                       // no id is open, so the first request must block
    [InlineData(Done)]                       // acknowledges an id nobody gave
    [InlineData(Wanted)]                     // asks for a transaction nobody offered
    [InlineData(First, Other)]               // another transaction
    [InlineData(First, Wanted, Wanted)]      // twice
    [InlineData(First, "8400f50203")]        // acknowledges two
    [InlineData(First, "8400f40103")]        // acknowledges the last id and does not block
    [InlineData(First, "8400f50100")]        // asks for no id
    public async Task APeerThatBreaksTheProtocolLosesTheConnection(params string[] requests)
    {
        using ProtocolReplay replay = Peer(requests);
        TxSubmission submission = new(replay.Channel);
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => submission.SubmitAsync(Transaction, TestContext.Current.CancellationToken));
        Assert.Same(error, (await Assert.ThrowsAsync<ConnectionClosedException>(() => replay.Channel.EnqueueChunkAsync(default, TestContext.Current.CancellationToken))).InnerException);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a0")]                             // a map
    [InlineData("84a3")]                           // cut off inside the body
    [InlineData("84a300d901028001800200")]         // cut off after the body
    [InlineData("84a300d901028001800200a0f5f600")] // a byte after the transaction
    public async Task BytesThatAreNoTransactionAreRefusedBeforeAnythingIsSent(string hex)
    {
        using ProtocolReplay replay = Peer(First);
        TxSubmission submission = new(replay.Channel);
        _ = await Assert.ThrowsAnyAsync<CborDecodeException>(() => submission.SubmitAsync(new EraTx(6, new CborEncodedValue(Convert.FromHexString(hex))), TestContext.Current.CancellationToken));
        replay.AssertNothingSent("Bytes that are no transaction wrote an outgoing frame.");
    }
}
