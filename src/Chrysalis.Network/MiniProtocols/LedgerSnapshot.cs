using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Network.Cbor.LocalStateQuery;
using Chrysalis.Network.MiniProtocols.Extensions;

namespace Chrysalis.Network.MiniProtocols;

/// <summary>
/// One acquired ledger state of a <see cref="LocalStateQuery"/> handler. Every query made through it is answered from
/// that state; the era-specific members ask the era once per snapshot, the first time one is used. Get it from
/// <see cref="LocalStateQuery.AcquireSnapshotAsync"/>; dispose it to release the state.
/// </summary>
/// <remarks>
/// One call at a time, as on the handler. Once it is disposed, or the handler releases or acquires again (each one-shot
/// helper such as <see cref="LocalStateQueryExtensions.GetTipAsync"/> acquires), a query through it on an open connection throws
/// <see cref="ObjectDisposedException"/> and sends nothing, and disposing it does nothing. After a query through it is cancelled
/// while it waits for its reply, the reply is still owed and the handler refuses further requests: dispose the client and connect again.
/// </remarks>
public sealed class LedgerSnapshot : IAsyncDisposable
{
    private readonly LocalStateQuery _owner;
    private readonly long _acquisition;

    internal LedgerSnapshot(LocalStateQuery owner, long acquisition)
    {
        _owner = owner;
        _acquisition = acquisition;
    }

    // False once the handler has released this state or acquired another.
    internal bool IsHeld => _owner.Holds(_acquisition);

    // The state's ledger era, asked by the first query that needs it.
    internal Era? Era { get; set; }

    /// <summary>Gets the ledger tip of this state. Result and errors: <see cref="LocalStateQueryExtensions.GetTipAsync"/>.</summary>
    public Task<LedgerTipResponse> GetTipAsync(CancellationToken cancellationToken = default) => LocalStateQueryExtensions.TipAsync(_owner, this, cancellationToken);

    /// <summary>Gets the current era of this state. Result and errors: <see cref="LocalStateQueryExtensions.GetCurrentEraAsync"/>.</summary>
    public Task<CurrentEraQueryResponse> GetCurrentEraAsync(CancellationToken cancellationToken = default) => LocalStateQueryExtensions.CurrentEraAsync(_owner, this, cancellationToken);

    /// <summary>Gets the system start of this state. Result and errors: <see cref="LocalStateQueryExtensions.GetSystemStartAsync"/>.</summary>
    public Task<SystemStartResponse> GetSystemStartAsync(CancellationToken cancellationToken = default) => LocalStateQueryExtensions.SystemStartAsync(_owner, this, cancellationToken);

    /// <summary>Gets the era history of this state. Result and errors: <see cref="LocalStateQueryExtensions.GetEraHistoryAsync"/>.</summary>
    public Task<EraHistoryResponse> GetEraHistoryAsync(CancellationToken cancellationToken = default) => LocalStateQueryExtensions.EraHistoryAsync(_owner, this, cancellationToken);

    /// <summary>Gets the current protocol parameters of this state. Result and errors: <see cref="LocalStateQueryExtensions.GetCurrentProtocolParamsAsync"/>.</summary>
    public Task<CurrentProtocolParamsResponse> GetCurrentProtocolParamsAsync(CancellationToken cancellationToken = default) => LocalStateQueryExtensions.CurrentProtocolParamsAsync(_owner, this, cancellationToken);

    /// <summary>Gets the UTxOs by address of this state. Result and errors: <see cref="LocalStateQueryExtensions.GetUtxosByAddressAsync"/>.</summary>
    /// <param name="addresses">List of addresses to query.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<UtxoByAddressResponse> GetUtxosByAddressAsync(List<ReadOnlyMemory<byte>> addresses, CancellationToken cancellationToken = default) => LocalStateQueryExtensions.UtxosByAddressAsync(_owner, this, addresses, cancellationToken);

    /// <summary>Gets the UTxOs by transaction input of this state. Result and errors: <see cref="LocalStateQueryExtensions.GetUtxosByTxInAsync"/>.</summary>
    /// <param name="txIns">List of transaction inputs to query.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<UtxoByAddressResponse> GetUtxosByTxInAsync(List<TransactionInput> txIns, CancellationToken cancellationToken = default) => LocalStateQueryExtensions.UtxosByTxInAsync(_owner, this, txIns, cancellationToken);

    /// <summary>Gets the stake accounts of this state. Result and errors: <see cref="LocalStateQueryExtensions.GetStakeAccountsAsync"/>.</summary>
    /// <param name="credentials">The stake credentials to look up; an empty list asks for nothing.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<StakeAccountsResponse> GetStakeAccountsAsync(List<Credential> credentials, CancellationToken cancellationToken = default) => LocalStateQueryExtensions.StakeAccountsAsync(_owner, this, credentials, cancellationToken);

    /// <summary>Gets the vote delegations of this state. Result and errors: <see cref="LocalStateQueryExtensions.GetVoteDelegationsAsync"/>.</summary>
    /// <param name="credentials">The stake credentials to look up; from cardano-node 10.6.0 on, an empty list asks for every account on the chain, and an older node answers an empty map.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<VoteDelegationsResponse> GetVoteDelegationsAsync(List<Credential> credentials, CancellationToken cancellationToken = default) => LocalStateQueryExtensions.VoteDelegationsAsync(_owner, this, credentials, cancellationToken);

    /// <summary>Gets the DRep states of this state. Result and errors: <see cref="LocalStateQueryExtensions.GetDRepStatesAsync"/>.</summary>
    /// <param name="credentials">The DRep credentials to look up; an empty list asks for every DRep.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<DRepStatesResponse> GetDRepStatesAsync(List<Credential> credentials, CancellationToken cancellationToken = default) => LocalStateQueryExtensions.DRepStatesAsync(_owner, this, credentials, cancellationToken);

    /// <summary>Gets the proposals of this state. Result and errors: <see cref="LocalStateQueryExtensions.GetProposalsAsync"/>.</summary>
    /// <param name="actionIds">The ids of the proposals to look up; an empty list asks for every proposal.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<ProposalsResponse> GetProposalsAsync(List<GovActionId> actionIds, CancellationToken cancellationToken = default) => LocalStateQueryExtensions.ProposalsAsync(_owner, this, actionIds, cancellationToken);

    /// <summary>Gets the stake distribution of this state. Result and errors: <see cref="LocalStateQueryExtensions.GetStakeDistributionAsync"/>.</summary>
    public Task<StakeDistributionResponse> GetStakeDistributionAsync(CancellationToken cancellationToken = default) => LocalStateQueryExtensions.StakeDistributionAsync(_owner, this, cancellationToken);

    /// <summary>Releases the state if the handler still holds it. A closed connection does not make this throw.</summary>
    public ValueTask DisposeAsync() => IsHeld ? _owner.DisposeAsync() : ValueTask.CompletedTask; // relies on the handler's dispose staying a best-effort release
}
