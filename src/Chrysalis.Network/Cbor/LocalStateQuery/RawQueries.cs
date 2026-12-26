using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Serialization.Utils;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Network.Cbor.LocalStateQuery;

/// <summary>
/// Provides pre-built query request objects for common LocalStateQuery mini-protocol queries.
/// </summary>
public static class RawQueries
{
    /// <summary>
    /// Gets a query request to retrieve the current Cardano era.
    /// </summary>
    public static QueryReq GetCurrentEra => new BaseQuery(0, new BaseQuery(2, new GlobalQuery(1)));

    /// <summary>
    /// Gets a query request to retrieve the system start: the UTC time of slot zero. It is not era-specific.
    /// </summary>
    public static QueryReq GetSystemStart => new GlobalQuery(1);

    /// <summary>
    /// Gets a query request to retrieve the era history: one summary per era the ledger knows. It is not era-specific.
    /// </summary>
    public static QueryReq GetEraHistory => new BaseQuery(0, new BaseQuery(2, new GlobalQuery(0)));

    /// <summary>
    /// Gets a query request to retrieve the current chain tip.
    /// </summary>
    /// <param name="era">The ledger era of the acquired state, Shelley or later, as the current-era query answered it.</param>
    public static QueryReq GetTip(Era era) => CreateBlockQuery(new GlobalQuery(0), era);

    /// <summary>
    /// Gets a query request to retrieve the current protocol parameters.
    /// </summary>
    /// <param name="era">The ledger era of the acquired state, Shelley or later, as the current-era query answered it.</param>
    public static QueryReq GetCurrentProtocolParams(Era era) => CreateBlockQuery(new GlobalQuery(3), era);

    /// <summary>
    /// Wraps a query in the block query envelope for the given ledger era.
    /// </summary>
    /// <param name="query">The inner query to wrap.</param>
    /// <param name="era">The ledger era of the acquired state, Shelley or later, as the current-era query answered it; not
    /// the negotiated version and not a transaction's era.</param>
    /// <returns>A <see cref="QueryReq"/> wrapped for that era's block query.</returns>
    public static QueryReq CreateBlockQuery(QueryReq query, Era era) => new BaseQuery(0, new BaseQuery(0, new BaseQuery((int)era, query)));

    /// <summary>
    /// Creates a query request to retrieve UTxOs at the specified addresses.
    /// An address given more than once, by its bytes, is named once, at its first place.
    /// </summary>
    /// <param name="addresses">The list of serialized address bytes to query UTxOs for.</param>
    /// <param name="era">The ledger era of the acquired state, Shelley or later, as the current-era query answered it.</param>
    /// <returns>A <see cref="QueryReq"/> for retrieving UTxOs by address.</returns>
    public static QueryReq GetUtxoByAddress(List<ReadOnlyMemory<byte>> addresses, Era era)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        return CreateBlockQuery(new UtxoByAddressQuery(6, [.. addresses.Distinct(ReadOnlyMemoryComparer.Instance)]), era);
    }

    /// <summary>
    /// Creates a query request to retrieve UTxOs for the specified transaction inputs.
    /// An input given more than once, by its transaction id bytes and index, is named once, at its first place.
    /// </summary>
    /// <param name="txIns">The list of transaction inputs to query UTxOs for.</param>
    /// <param name="era">The ledger era of the acquired state, Shelley or later, as the current-era query answered it.</param>
    /// <returns>A <see cref="QueryReq"/> for retrieving UTxOs by transaction input.</returns>
    public static QueryReq GetUtxoByTxIns(List<TransactionInput> txIns, Era era)
    {
        ArgumentNullException.ThrowIfNull(txIns);
        return CreateBlockQuery(new UtxoByTxInQuery(15, [.. txIns.DistinctBy(txIn => (txIn.TransactionId, txIn.Index))]), era);
    }

    /// <summary>
    /// Creates a query request for the stake accounts of the given credentials: the pool each one delegates to and its rewards
    /// (the node's <c>GetFilteredDelegationsAndRewardAccounts</c>, tag 10). An empty list asks for nothing.
    /// </summary>
    /// <param name="credentials">The stake credentials. A credential given more than once is named once.</param>
    /// <param name="era">The ledger era of the acquired state, Conway or later, as the current-era query answered it.</param>
    /// <returns>A <see cref="QueryReq"/> for the stake accounts.</returns>
    public static QueryReq GetStakeAccounts(List<Credential> credentials, Era era) => WithCredentials(10, credentials, era);

    /// <summary>
    /// Creates a query request for the DRep each of the given stake credentials delegates its vote to (the node's
    /// <c>GetFilteredVoteDelegatees</c>, tag 28). From cardano-node 10.6.0 on, an empty list asks for every account on the chain, which is very large on mainnet; an older node answers an empty map.
    /// </summary>
    /// <param name="credentials">The stake credentials. A credential given more than once is named once.</param>
    /// <param name="era">The ledger era of the acquired state, Conway or later, as the current-era query answered it.</param>
    /// <returns>A <see cref="QueryReq"/> for the vote delegations.</returns>
    public static QueryReq GetVoteDelegations(List<Credential> credentials, Era era) => WithCredentials(28, credentials, era);

    /// <summary>
    /// Creates a query request for the state of the given DReps (the node's <c>GetDRepState</c>, tag 25). An empty list asks for every DRep.
    /// </summary>
    /// <param name="credentials">The DRep credentials. A credential given more than once is named once.</param>
    /// <param name="era">The ledger era of the acquired state, Conway or later, as the current-era query answered it.</param>
    /// <returns>A <see cref="QueryReq"/> for the DRep states.</returns>
    public static QueryReq GetDRepStates(List<Credential> credentials, Era era) => WithCredentials(25, credentials, era);

    /// <summary>
    /// Creates a query request for the given governance proposals with their votes, as of the last epoch boundary (the node's
    /// <c>GetProposals</c>, tag 31). An empty list asks for every proposal.
    /// The request needs node-to-client version 17: <see cref="MiniProtocols.LocalStateQuery.QueryAsync(QueryReq, Handshake.N2CVersion, CancellationToken)"/> with that minimum checks it.
    /// </summary>
    /// <param name="actionIds">The ids of the proposals. An id given more than once is named once, at its first place.</param>
    /// <param name="era">The ledger era of the acquired state, Conway or later, as the current-era query answered it.</param>
    /// <returns>A <see cref="QueryReq"/> for the proposals.</returns>
    public static QueryReq GetProposals(List<GovActionId> actionIds, Era era)
    {
        ArgumentNullException.ThrowIfNull(actionIds);
        return WithSet(31, actionIds.Distinct(), era);
    }

    /// <summary>
    /// Gets a query request for the stake distribution: each pool's share, stake and VRF key hash, and the total active stake
    /// (the node's <c>GetStakeDistribution2</c>, tag 37).
    /// The request needs node-to-client version 21: <see cref="MiniProtocols.LocalStateQuery.QueryAsync(QueryReq, Handshake.N2CVersion, CancellationToken)"/> with that minimum checks it.
    /// </summary>
    /// <param name="era">The ledger era of the acquired state, Conway or later, as the current-era query answered it.</param>
    public static QueryReq GetStakeDistribution(Era era) => CreateBlockQuery(new GlobalQuery(37), era);

    // Credentials in the node's order: scripts (1) before keys (0), then by hash, each once (cardano-ledger 8af7a3a915,
    // libs/cardano-ledger-core/src/Cardano/Ledger/Credential.hs:98-101). The node reads tag 25's set strictly and refuses any other order.
    private static QueryReq WithCredentials(ulong query, List<Credential> credentials, Era era)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        return WithSet(query, credentials.Distinct().OrderByDescending(credential => credential.Type).ThenBy(credential => credential.Hash), era);
    }

    // [query, set]: the set as the node reads every argument set, tag 258 around a definite list (cardano-binary 1.9.1.0, FromCBOR.hs:555-578;
    // ouroboros-consensus 5.5.0.0, Shelley/Ledger/Query.hs:847, :861, :868-869, :872).
    private static QueryReq WithSet<T>(ulong query, IEnumerable<T> items, Era era) =>
        CreateBlockQuery(new GlobalQuery(query, raw: default, arguments: CborSerializer.SerializeToMemory(CborList.Create(items, hasSetTag: true)), argumentCount: 1, isIndefinite: false), era);
}


/// <summary>
/// Base type for all LocalStateQuery request structures, serialized as CBOR.
/// </summary>
[CborSerializable]
[CborUnion]
public readonly partial union QueryReq(BaseQuery, GlobalQuery, UtxoByAddressQuery, UtxoByTxInQuery) : ICborType
{
    /// <summary>Reads a <see cref="QueryReq"/> and reports the number of bytes consumed.</summary>
    public static QueryReq Read(ReadOnlyMemory<byte> data, out int bytesConsumed) =>
        QueryUnionReader.Read(data, out bytesConsumed);
}

/// <summary>
/// Represents a query as a <c>[selector, inner]</c> pair in the LocalStateQuery mini-protocol: a numeric selector and the query it applies to.
/// </summary>
/// <param name="Query">The numeric selector at this level, such as an era index.</param>
/// <param name="InnerQuery">The nested inner query, or null for terminal queries.</param>
[CborSerializable]
[CborList]
public partial record BaseQuery(
    [CborOrder(0)] int Query,
    [CborOrder(1)] QueryReq? InnerQuery
) : CborRecord;

internal readonly record struct BaseQueryValidator : ICborValidator<BaseQuery>
{
    public bool Validate(BaseQuery input) => !input.InnerQuery.HasValue || input.InnerQuery.GetValueOrDefault() != default;
}

/// <summary>
/// Represents a UTxO-by-address query in the LocalStateQuery mini-protocol.
/// </summary>
/// <param name="Idx">The CBOR message type index for UTxO-by-address queries.</param>
/// <param name="Addresses">The list of serialized address bytes to query.</param>
[CborSerializable]
[CborList]
public partial record UtxoByAddressQuery(
    [CborOrder(0)] ulong Idx,
    [CborOrder(1)] List<ReadOnlyMemory<byte>> Addresses
) : CborRecord;

/// <summary>
/// Represents a UTxO-by-transaction-input query in the LocalStateQuery mini-protocol.
/// </summary>
/// <param name="Idx">The CBOR message type index for UTxO-by-transaction-input queries.</param>
/// <param name="TxIns">The list of transaction inputs to query.</param>
[CborSerializable]
[CborList]
public partial record UtxoByTxInQuery(
    [CborOrder(0)] ulong Idx,
    [CborOrder(1)] List<TransactionInput> TxIns
) : CborRecord;
