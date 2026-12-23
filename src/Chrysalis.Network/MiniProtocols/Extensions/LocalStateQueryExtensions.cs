using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Network.Cbor.Common;
using Chrysalis.Network.Cbor.LocalStateQuery;
using Chrysalis.Network.Cbor.LocalStateQuery.Messages;
using Chrysalis.Network.Multiplexer;
using SAIB.Cbor;

namespace Chrysalis.Network.MiniProtocols.Extensions;

/// <summary>
/// Extension methods for the LocalStateQuery protocol.
/// </summary>
public static class LocalStateQueryExtensions
{
    private const string DeserializationError = "Failed to deserialize response";

    /// <summary>
    /// Sends <paramref name="query"/> and returns its answer; with <paramref name="eraQuery"/> the answer is the ledger era,
    /// and it sends the query built for that era. With <paramref name="held"/> null it first acquires fresh state at the
    /// volatile tip and releases it after; otherwise it uses the snapshot's state and asks the era once per snapshot.
    /// </summary>
    private static async Task<T> ExecuteAsync<T>(
        LocalStateQuery localStateQuery,
        LedgerSnapshot? held,
        QueryReq query,
        Func<Era, QueryReq>? eraQuery,
        Era newest,
        CancellationToken cancellationToken) where T : CborRecord
    {
        // Reject before any lifecycle message, including the re-acquire that replaces an existing snapshot.
        localStateQuery.EnsureBuiltInQueryVersion();
        if (held is null)
        {
            await localStateQuery.AcquireAsync(null, cancellationToken).ConfigureAwait(false); // null = volatile tip
        }
        else
        {
            ObjectDisposedException.ThrowIf(!held.IsHeld, held);
        }

        bool succeeded = false;
        try
        {
            T result;
            if (eraQuery is null)
            {
                result = DecodeResult<T>(await localStateQuery.QueryAsync(query, cancellationToken).ConfigureAwait(false), eraSpecific: false);
            }
            else
            {
                Era era = held?.Era ?? LedgerEra(await localStateQuery.QueryAsync(query, cancellationToken).ConfigureAwait(false));
                held?.Era = era;
                if (era > newest) { throw Unqueryable((ulong)era); }
                result = DecodeResult<T>(await localStateQuery.QueryAsync(eraQuery(era), cancellationToken).ConfigureAwait(false), eraSpecific: true);
            }
            succeeded = true;
            return result;
        }
        finally
        {
            if (held is null)
            {
                try { await localStateQuery.ReleaseAsync(cancellationToken).ConfigureAwait(false); }
                catch (ConnectionClosedException) when (!succeeded) { }
                catch (OperationCanceledException) when (!succeeded) { }
            }
        }
    }


    /// <summary>
    /// Gets the current chain tip. Always re-acquires state to ensure fresh data.
    /// </summary>
    /// <param name="localStateQuery">The LocalStateQuery protocol instance.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task yielding the ledger tip as a <see cref="LedgerTipResponse"/>; this query reports no block number.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the node's ledger is in Byron or in an era these helpers cannot query, including Dijkstra (7), when the node answers in another era than it reported, or when a result cannot be decoded.</exception>
    /// <exception cref="CborDecodeException">Thrown when the node's reply is not a well-formed result message.</exception>
    public static Task<LedgerTipResponse> GetTipAsync(this LocalStateQuery localStateQuery, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(localStateQuery);
        return TipAsync(localStateQuery, null, cancellationToken);
    }

    // One definition per query: the helper above runs it on fresh state (held null), LedgerSnapshot on its own state.
    internal static Task<LedgerTipResponse> TipAsync(LocalStateQuery localStateQuery, LedgerSnapshot? held, CancellationToken cancellationToken) =>
        ExecuteAsync<LedgerTipResponse>(localStateQuery, held, RawQueries.GetCurrentEra, RawQueries.GetTip, Era.Conway, cancellationToken);

    /// <summary>
    /// Gets the current era of the Cardano blockchain. Always re-acquires state to ensure fresh data.
    /// </summary>
    /// <param name="localStateQuery">The LocalStateQuery protocol instance.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task yielding the current era response.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the result cannot be decoded.</exception>
    /// <exception cref="CborDecodeException">Thrown when the node's reply is not a well-formed result message.</exception>
    public static Task<CurrentEraQueryResponse> GetCurrentEraAsync(this LocalStateQuery localStateQuery, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(localStateQuery);
        return CurrentEraAsync(localStateQuery, null, cancellationToken);
    }

    internal static Task<CurrentEraQueryResponse> CurrentEraAsync(LocalStateQuery localStateQuery, LedgerSnapshot? held, CancellationToken cancellationToken) =>
        ExecuteAsync<CurrentEraQueryResponse>(localStateQuery, held, RawQueries.GetCurrentEra, null, Era.Conway, cancellationToken);

    /// <summary>
    /// Gets the system start, the UTC time of slot zero, in any era. Always re-acquires state to ensure fresh data.
    /// </summary>
    /// <param name="localStateQuery">The LocalStateQuery protocol instance.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task yielding the system start.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the result cannot be decoded.</exception>
    /// <exception cref="CborDecodeException">Thrown when the node's reply is not a well-formed result message.</exception>
    public static Task<SystemStartResponse> GetSystemStartAsync(this LocalStateQuery localStateQuery, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(localStateQuery);
        return SystemStartAsync(localStateQuery, null, cancellationToken);
    }

    internal static Task<SystemStartResponse> SystemStartAsync(LocalStateQuery localStateQuery, LedgerSnapshot? held, CancellationToken cancellationToken) =>
        ExecuteAsync<SystemStartResponse>(localStateQuery, held, RawQueries.GetSystemStart, null, Era.Conway, cancellationToken);

    /// <summary>
    /// Gets the era history, one summary per era the ledger knows, in any era. Always re-acquires state to ensure fresh data.
    /// </summary>
    /// <param name="localStateQuery">The LocalStateQuery protocol instance.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task yielding the era history.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the result cannot be decoded.</exception>
    /// <exception cref="CborDecodeException">Thrown when the node's reply is not a well-formed result message.</exception>
    public static Task<EraHistoryResponse> GetEraHistoryAsync(this LocalStateQuery localStateQuery, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(localStateQuery);
        return EraHistoryAsync(localStateQuery, null, cancellationToken);
    }

    internal static Task<EraHistoryResponse> EraHistoryAsync(LocalStateQuery localStateQuery, LedgerSnapshot? held, CancellationToken cancellationToken) =>
        ExecuteAsync<EraHistoryResponse>(localStateQuery, held, RawQueries.GetEraHistory, null, Era.Conway, cancellationToken);

    /// <summary>
    /// Gets the current protocol parameters from the Cardano node. Always re-acquires state to ensure fresh data.
    /// </summary>
    /// <param name="localStateQuery">The LocalStateQuery protocol instance.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task yielding the current protocol parameters.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the node's ledger is in Byron or in an era after Dijkstra, when the node answers in another era than it reported, or when a result cannot be decoded.</exception>
    /// <exception cref="CborDecodeException">Thrown when the node's reply is not a well-formed result message.</exception>
    public static Task<CurrentProtocolParamsResponse> GetCurrentProtocolParamsAsync(this LocalStateQuery localStateQuery, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(localStateQuery);
        return CurrentProtocolParamsAsync(localStateQuery, null, cancellationToken);
    }

    internal static Task<CurrentProtocolParamsResponse> CurrentProtocolParamsAsync(LocalStateQuery localStateQuery, LedgerSnapshot? held, CancellationToken cancellationToken) =>
        ExecuteAsync<CurrentProtocolParamsResponse>(localStateQuery, held, RawQueries.GetCurrentEra, RawQueries.GetCurrentProtocolParams, Era.Dijkstra, cancellationToken);

    /// <summary>
    /// Gets UTxOs by address.
    /// </summary>
    /// <param name="localStateQuery">The LocalStateQuery protocol instance.</param>
    /// <param name="addresses">List of addresses to query.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task yielding the UTxO response.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the node's ledger is in Byron or in an era these helpers cannot query, including Dijkstra (7), when the node answers in another era than it reported, or when a result cannot be decoded.</exception>
    /// <exception cref="CborDecodeException">Thrown when the node's reply is not a well-formed result message.</exception>
    public static Task<UtxoByAddressResponse> GetUtxosByAddressAsync(
        this LocalStateQuery localStateQuery,
        List<ReadOnlyMemory<byte>> addresses,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(localStateQuery);
        return UtxosByAddressAsync(localStateQuery, null, addresses, cancellationToken);
    }

    internal static Task<UtxoByAddressResponse> UtxosByAddressAsync(LocalStateQuery localStateQuery, LedgerSnapshot? held, List<ReadOnlyMemory<byte>> addresses, CancellationToken cancellationToken) =>
        ExecuteAsync<UtxoByAddressResponse>(localStateQuery, held, RawQueries.GetCurrentEra, era => RawQueries.GetUtxoByAddress(addresses, era), Era.Conway, cancellationToken);

    /// <summary>
    /// Gets UTxOs by transaction inputs.
    /// </summary>
    /// <param name="localStateQuery">The LocalStateQuery protocol instance.</param>
    /// <param name="txIns">List of transaction inputs to query.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task yielding the UTxO response.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the node's ledger is in Byron or in an era these helpers cannot query, including Dijkstra (7), when the node answers in another era than it reported, or when a result cannot be decoded.</exception>
    /// <exception cref="CborDecodeException">Thrown when the node's reply is not a well-formed result message.</exception>
    public static Task<UtxoByAddressResponse> GetUtxosByTxInAsync(
        this LocalStateQuery localStateQuery,
        List<TransactionInput> txIns,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(localStateQuery);
        return UtxosByTxInAsync(localStateQuery, null, txIns, cancellationToken);
    }

    internal static Task<UtxoByAddressResponse> UtxosByTxInAsync(LocalStateQuery localStateQuery, LedgerSnapshot? held, List<TransactionInput> txIns, CancellationToken cancellationToken) =>
        ExecuteAsync<UtxoByAddressResponse>(localStateQuery, held, RawQueries.GetCurrentEra, era => RawQueries.GetUtxoByTxIns(txIns, era), Era.Conway, cancellationToken);

    /// <summary>Decodes a helper's result, or throws for an era mismatch or a result that cannot be decoded.</summary>
    private static T DecodeResult<T>(Result result, bool eraSpecific) where T : CborRecord
    {
        ReadOnlyMemory<byte> raw = result.QueryResult.Raw;
        try
        {
            // An era-specific query answers [value], or [queryEra, ledgerEra] when the ledger is in another era
            // (ouroboros-consensus 5.4.0.0, HardFork/Combinator/Serialisation/Common.hs:540-557).
            return eraSpecific && raw.Span is [0x82, ..]
                ? throw EraMismatch(raw)
                : CborSerializer.Deserialize<T>(raw);
        }
        catch (CborDecodeException error)
        {
            throw new InvalidOperationException($"{DeserializationError}: {error.Message}", error);
        }
    }

    // Byron reads a query as a one-byte tag (ouroboros-consensus 5.4.0.0, Byron/Ledger/Ledger.hs:556-565), and an era after
    // Dijkstra is refused, as no helper reads its answer.
    private static Era LedgerEra(Result result)
    {
        ulong index = DecodeResult<CurrentEraQueryResponse>(result, eraSpecific: false).CurrentEra;
        // The bound is written out, so a new member of Era does not move it; ExecuteAsync holds each helper to its own newest era.
        return index is > (ulong)Era.Byron and <= (ulong)Era.Dijkstra
            ? (Era)index
            : throw Unqueryable(index);
    }

    private static InvalidOperationException Unqueryable(ulong index) =>
        new($"The node's ledger is in era {index}, which these helpers cannot query.");

    private static InvalidOperationException EraMismatch(ReadOnlyMemory<byte> raw)
    {
        try
        {
            return new InvalidOperationException(CborText.EraMismatch(raw.Span, "query"));
        }
        catch (CborException error)
        {
            throw CborError.Wrap(error, raw, "Result.QueryResult", "era mismatch [[index, name], [index, name]]");
        }
    }
}
