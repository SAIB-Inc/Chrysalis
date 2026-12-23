using System.Globalization;
using System.Net;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Network.Cbor.LocalTxMonitor;
using Chrysalis.Tx.Providers;
using Chrysalis.Codec;
using Xunit;

namespace Chrysalis.Tx.Test.Providers;

#pragma warning disable JSON002 // Test fixtures include JSON fragments or malformed JSON.
public class ProviderContractTests
{
    // Operations 0 to 7 use HTTP on Blockfrost; 8 to 14 and 16 use it on Kupmios; 15 is local; 17 to 21 use it on Koios.
    public static IEnumerable<object[]> Operations => Enumerable.Range(0, 22).Select(i => new object[] { i });

    [Theory]
    [InlineData(0, "\"incomplete")]
    [InlineData(0, "{}")]
    [InlineData(1, "{\"result\":")]
    [InlineData(1, "{\"result\":{}}")]
    [InlineData(2, "\"incomplete")]
    [InlineData(2, "{}")]
    [InlineData(0, "\"zz\"")]
    [InlineData(1, "{\"result\":{\"transaction\":{\"id\":\"zz\"}}}")]
    [InlineData(2, "\"zz\"")]
    public async Task UnusableSuccessfulSubmitHasAnUnknownOutcome(int provider, string body)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using StubHttpHandler stub = new(_ => StubHttpHandler.Json(body));
        using Blockfrost b = new("CANARY-test-project", NetworkType.Preprod, url: "https://blockfrost.test/", handler: stub);
        using Kupmios k = KupmiosTests.Create(stub);
        using Koios koios = new(NetworkType.Preprod, url: "https://koios.test/", handler: stub);
        ProviderException error = await Assert.ThrowsAsync<ProviderException>(() => provider switch
        {
            0 => b.SubmitTransactionAsync(BlockfrostTests.Transaction, timeout.Token),
            1 => k.SubmitTransactionAsync(BlockfrostTests.Transaction, timeout.Token),
            _ => koios.SubmitTransactionAsync(BlockfrostTests.Transaction, timeout.Token)
        });
        Assert.Contains("the transaction may have been accepted", error.Message, StringComparison.Ordinal);
        Assert.False(error.IsTransient);
        Assert.Null(error.InnerException);
        Assert.Single(stub.Requests);
    }

    // The answers to a submission and whether each leaves its outcome unknown: a gateway may time out or fail after it passed the transaction on.
    private static readonly (int Status, bool Marked)[] SubmissionAnswers =
        [(408, true), (500, true), (502, true), (504, true), (524, true), (599, true), (400, false), (404, false), (429, false)];

    // Providers 0, 1 and 2 are Blockfrost, Kupmios and Koios.
    public static IEnumerable<object[]> SubmissionStatuses => Enumerable.Range(0, 3)
        .SelectMany(provider => SubmissionAnswers.Select(answer => new object[] { provider, answer.Status, answer.Marked }));

    [Theory]
    [MemberData(nameof(SubmissionStatuses))]
    public async Task SubmissionAnsweredWithATimeoutOrServerErrorHasAnUnknownOutcome(int provider, int status, bool marked)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using StubHttpHandler stub = new(_ =>
        {
            HttpResponseMessage response = StubHttpHandler.Json("gateway down", (HttpStatusCode)status);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(7));
            return response;
        });
        using Blockfrost b = new("CANARY-test-project", NetworkType.Preprod, url: "https://blockfrost.test/", handler: stub);
        using Kupmios k = KupmiosTests.Create(stub);
        using Koios koios = new(NetworkType.Preprod, url: "https://koios.test/", handler: stub);
        ProviderStatusException error = await Assert.ThrowsAsync<ProviderStatusException>(() => provider switch
        {
            0 => b.SubmitTransactionAsync(BlockfrostTests.Transaction, timeout.Token),
            1 => k.SubmitTransactionAsync(BlockfrostTests.Transaction, timeout.Token),
            _ => koios.SubmitTransactionAsync(BlockfrostTests.Transaction, timeout.Token)
        });
        string name = provider switch { 0 => nameof(Blockfrost), 1 => nameof(Kupmios), _ => nameof(Koios) };
        string reason = $"{name} SubmitTransactionAsync: HTTP {status.ToString(CultureInfo.InvariantCulture)}: gateway down";
        Assert.Equal(marked ? reason + "; the transaction may have been accepted" : reason, error.Message);
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(7), error.RetryAfter);
        Assert.Equal("gateway down", error.Detail);
        Assert.Equal(status is 408 or 429 or >= 500, error.IsTransient);
        Assert.Null(error.InnerException);
        Assert.Single(stub.Requests);
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task FailuresAndCancellationRespectTheProviderContract(int operation)
    {
        const string canary = "CANARY-xqz62vn8-jt54w4x9";
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using CancellationTokenSource canceled = new(TimeSpan.FromSeconds(10));
        await canceled.CancelAsync();
        int mode = 0;
        using StubHttpHandler stub = new(_ => mode switch
        {
            0 => StubHttpHandler.Json(canary, HttpStatusCode.TooManyRequests),
            1 => throw new IOException(canary),
            _ => StubHttpHandler.Json("<html>" + canary)
        });
        using Blockfrost blockfrost = new(canary, NetworkType.Preprod, url: "https://blockfrost.test/", handler: stub);
        using Kupmios kupmios = new($"https://kupo.test/{canary}/", $"https://ogmios.test/{canary}/", NetworkType.Preprod, handler: stub);
        using Koios koios = new(NetworkType.Preprod, canary, $"https://koios.test/{canary}/", stub);
        async Task Call(CancellationToken ct) => await Invoke(operation, blockfrost, kupmios, koios, ct);
        OperationCanceledException failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Call(canceled.Token));
        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.Null(failure.InnerException);
        Assert.Empty(stub.Requests);
        if (operation == 15)
        {
            await Assert.ThrowsAsync<NotSupportedException>(() => Call(timeout.Token));
            Assert.Empty(stub.Requests);
            return;
        }
        for (; mode < 3; mode++)
        {
            ProviderException error = await Assert.ThrowsAnyAsync<ProviderException>(() => Call(timeout.Token));
            Assert.Equal(mode < 2, error.IsTransient);
            if (mode == 0) { Assert.Equal(HttpStatusCode.TooManyRequests, Assert.IsType<ProviderStatusException>(error).StatusCode); }
            if (mode == 2) { Assert.Contains("unusable response", error.Message, StringComparison.Ordinal); }
            Assert.Null(error.InnerException);
            ProviderHttpTests.AssertNoCanary(error, canary);
        }
        Assert.Equal(3, stub.Requests.Count);
    }

    [Fact]
    public async Task ArgumentOrderAndEmptyListsMakeNoRequest()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using CancellationTokenSource canceled = new(TimeSpan.FromSeconds(10));
        await canceled.CancelAsync();
        using StubHttpHandler stub = new(_ => throw new InvalidOperationException("Unexpected request."));
        using Blockfrost blockfrost = new("CANARY-contract-key", NetworkType.Preprod, url: "https://blockfrost.test/", handler: stub);
        using Kupmios kupmios = KupmiosTests.Create(stub);
        using Koios koios = new(NetworkType.Preprod, url: "https://koios.test/", handler: stub);
        await Assert.ThrowsAsync<ArgumentNullException>(() => blockfrost.GetUtxosAsync((List<string>)null!, canceled.Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => kupmios.GetUtxosAsync(null!, canceled.Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => koios.GetUtxosAsync(null!, canceled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blockfrost.GetUtxosAsync([], canceled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => kupmios.GetUtxosAsync([], canceled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => koios.GetUtxosAsync([], canceled.Token));
        Assert.Empty(await blockfrost.GetUtxosAsync([], timeout.Token));
        Assert.Empty(await kupmios.GetUtxosAsync([], timeout.Token));
        Assert.Empty(await koios.GetUtxosAsync([], timeout.Token));
        Assert.Empty(await kupmios.GetUtxosByPaymentKeysAsync([], timeout.Token));
        Assert.Empty(await kupmios.GetUtxosByOutRefsAsync([], timeout.Token));
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData('0', 64, true)]
    [InlineData('0', 0, false)]
    [InlineData(' ', 64, false)]
    [InlineData('0', 62, false)]
    [InlineData('0', 63, false)]
    [InlineData('0', 65, false)]
    [InlineData('0', 66, false)]
    [InlineData('z', 64, false)]
    public async Task TransactionHashesAreCheckedBeforeIo(char digit, int length, bool valid)
    {
        using CancellationTokenSource canceled = new(TimeSpan.FromSeconds(10));
        await canceled.CancelAsync();
        string hash = new(digit, length);
        using StubHttpHandler stub = new(_ => throw new InvalidOperationException("Unexpected request."));
        using Kupmios kupmios = KupmiosTests.Create(stub);
        await using Ouroboros ouroboros = new("missing-test-node.sock", NetworkType.Preprod);
        if (valid)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ouroboros.GetUtxoByOutRefAsync(TxId.Parse(hash), 0, canceled.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => kupmios.GetUtxoByOutRefAsync(TxId.Parse(hash), 0, canceled.Token));
            _ = LocalTxMonitorMessages.HasTx(hash);
        }
        else
        {
            _ = Assert.Throws<FormatException>(() => TxId.Parse(hash));
            _ = Assert.Throws<ArgumentException>(() => LocalTxMonitorMessages.HasTx(hash));
        }
        Assert.Empty(stub.Requests);
    }

    private static Task Invoke(int operation, Blockfrost b, Kupmios k, Koios koios, CancellationToken cancellationToken) => operation switch
    {
        0 => b.GetUtxosAsync(BlockfrostTests.Address, cancellationToken),
        1 => b.GetUtxosAsync([BlockfrostTests.Address], cancellationToken),
        2 => b.GetParametersAsync(cancellationToken),
        3 => b.GetUtxoByOutRefAsync(BlockfrostTests.HashId, 0, cancellationToken),
        4 => b.GetTransactionMetadataAsync(BlockfrostTests.HashId, cancellationToken),
        5 => b.SubmitTransactionAsync(BlockfrostTests.Transaction, cancellationToken),
        6 => b.EvaluateTransactionAsync(BlockfrostTests.Transaction, cancellationToken),
        7 => b.GetScriptAsync(new ScriptHash(new byte[28]), cancellationToken),
        8 => k.GetUtxosAsync([BlockfrostTests.Address], cancellationToken),
        9 => k.GetUtxoByOutRefAsync(BlockfrostTests.HashId, 0, cancellationToken),
        10 => k.GetUtxoByOutRefAsync(TransactionInput.Create(new TxId(new byte[32]), 0), cancellationToken),
        11 => k.GetUtxosByOutRefsAsync([TransactionInput.Create(new TxId(new byte[32]), 0)], cancellationToken),
        12 => k.GetUtxosByPaymentKeyAsync(BlockfrostTests.Hash, cancellationToken),
        13 => k.GetUtxosByPaymentKeysAsync([BlockfrostTests.Hash], cancellationToken),
        14 => k.GetParametersAsync(cancellationToken),
        15 => k.GetTransactionMetadataAsync(BlockfrostTests.HashId, cancellationToken),
        16 => k.SubmitTransactionAsync(BlockfrostTests.Transaction, cancellationToken),
        17 => koios.GetUtxosAsync([BlockfrostTests.Address], cancellationToken),
        18 => koios.GetParametersAsync(cancellationToken),
        19 => koios.GetUtxoByOutRefAsync(BlockfrostTests.HashId, 0, cancellationToken),
        20 => koios.GetTransactionMetadataAsync(BlockfrostTests.HashId, cancellationToken),
        21 => koios.SubmitTransactionAsync(BlockfrostTests.Transaction, cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };
}
