using System.Numerics;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Network.Cbor.Common;

namespace Chrysalis.Network.Cbor.LocalStateQuery;

/// <summary>
/// Represents the response to a current era query in the LocalStateQuery mini-protocol.
/// </summary>
/// <param name="CurrentEra">The numeric identifier of the current Cardano era.</param>
[CborSerializable]
public partial record CurrentEraQueryResponse(
    ulong CurrentEra
) : CborRecord;

/// <summary>
/// Represents the response to a UTxO-by-address query in the LocalStateQuery mini-protocol.
/// The one-item list is consensus's era-match wrapper, <c>[utxos]</c>; <c>[queryEra, ledgerEra]</c> is an era mismatch.
/// </summary>
/// <param name="Utxos">A map of transaction inputs to their corresponding transaction outputs.</param>
[CborSerializable]
[CborList]
public partial record UtxoByAddressResponse(
    [CborOrder(0)] Dictionary<TransactionInput, TransactionOutput> Utxos
) : CborRecord;

/// <summary>
/// Represents the response to a current protocol parameters query in the LocalStateQuery mini-protocol.
/// A Dijkstra node answers with 54 places, a Conway node with 31 and a Babbage node with 22.
/// The one-item list is consensus's era-match wrapper, <c>[params]</c>; <c>[queryEra, ledgerEra]</c> is an era mismatch.
/// </summary>
/// <param name="ProtocolParams">The current protocol parameters of the Cardano network.</param>
[CborSerializable]
[CborList]
public partial record CurrentProtocolParamsResponse(
    [CborOrder(0)] ProtocolParams ProtocolParams
) : CborRecord;

/// <summary>
/// The answer to the ledger-tip query: a point in consensus's one-item era-match wrapper, <c>[point]</c>.
/// </summary>
/// <param name="Point">The point (slot and block hash) at the tip of the ledger.</param>
[CborSerializable]
[CborList]
public partial record LedgerTipResponse(
    [CborOrder(0)] Point Point
) : CborRecord;

/// <summary>
/// The answer to the system-start query: the UTC time of slot zero, in the node's three fields.
/// </summary>
/// <param name="Year">The year.</param>
/// <param name="DayOfYear">The day of the year, counted from 1.</param>
/// <param name="PicosecondsOfDay">The time of day in picoseconds.</param>
[CborSerializable]
[CborList]
public partial record SystemStartResponse(
    [CborOrder(0)] int Year,
    [CborOrder(1)] int DayOfYear,
    [CborOrder(2)] ulong PicosecondsOfDay
) : CborRecord
{
    /// <summary>The system start as a UTC time, cut to 100 nanoseconds; the three fields keep the node's exact value.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the date and time fall outside the <see cref="DateTimeOffset"/> range.</exception>
    public DateTimeOffset Utc => new DateTimeOffset(Year, 1, 1, 0, 0, 0, TimeSpan.Zero).AddDays(DayOfYear - 1).AddTicks((long)(PicosecondsOfDay / 100_000));
}

/// <summary>
/// The answer to the era-history query: one summary per era the node's ledger knows, oldest first.
/// </summary>
/// <param name="Summaries">The era summaries, in era order.</param>
[CborSerializable]
public partial record EraHistoryResponse(List<EraSummary> Summaries) : CborRecord;

/// <summary>
/// One era of the era history.
/// </summary>
/// <param name="Start">Where the era starts.</param>
/// <param name="End">Where the era ends, or null when the node knows no end.</param>
/// <param name="Parameters">The era's slot and epoch parameters.</param>
[CborSerializable]
[CborList]
[CborDefinite]
public partial record EraSummary(
    [CborOrder(0)] EraBound Start,
    [CborOrder(1)] EraBound? End,
    [CborOrder(2)] EraParams Parameters
) : CborRecord;

/// <summary>
/// The start or the end of an era. Node 11.2.0 and later send four fields; earlier nodes send three.
/// </summary>
/// <param name="Time">The time since the system start in picoseconds, as the node wrote it; read it with <see cref="TimePicoseconds"/>.</param>
/// <param name="Slot">The slot.</param>
/// <param name="Epoch">The epoch.</param>
/// <param name="NextPerasRound">The next Peras round, or null when the node sent three fields.</param>
[CborSerializable]
[CborList]
public partial record EraBound(
    [CborOrder(0)] PlutusBigInt Time,
    [CborOrder(1)] ulong Slot,
    [CborOrder(2)] ulong Epoch,
    [CborOrder(3)] ulong? NextPerasRound
) : CborRecord
{
    /// <summary>The time since the system start in picoseconds; past 2^64 the node writes it as a bignum.</summary>
    /// <exception cref="InvalidOperationException">Thrown when the node sent a negative time.</exception>
    public BigInteger TimePicoseconds => ToTimePicoseconds(Time);

    private static BigInteger ToTimePicoseconds(PlutusBigInt time) => time switch
    {
        PlutusUint64 small => small.Value,
        PlutusBigUint big => new BigInteger(big.Value.Span, isUnsigned: true, isBigEndian: true),
        PlutusInt { Value: >= 0 } i32 => i32.Value,
        PlutusInt64 { Value: >= 0 } i64 => i64.Value,
        PlutusInt or PlutusInt64 or PlutusBigNint => throw new InvalidOperationException("The node sent a negative time for an era bound."),
        null => throw CborUnionWire.Uninitialized(nameof(PlutusBigInt))
    };
}

/// <summary>
/// The parameters of one era.
/// </summary>
/// <param name="EpochSize">The number of slots in an epoch.</param>
/// <param name="SlotLengthMilliseconds">The length of a slot in milliseconds.</param>
/// <param name="SafeZone">How far past the ledger tip the era is known not to end.</param>
/// <param name="GenesisWindow">The Genesis window in slots.</param>
/// <param name="PerasRoundLength">The Peras round length in slots, or null when the era has no Peras.</param>
[CborSerializable]
[CborList]
public partial record EraParams(
    [CborOrder(0)] ulong EpochSize,
    [CborOrder(1)] ulong SlotLengthMilliseconds,
    [CborOrder(2)] EraSafeZone SafeZone,
    [CborOrder(3)] ulong GenesisWindow,
    [CborOrder(4)] ulong? PerasRoundLength
) : CborRecord;

/// <summary>
/// The safe zone of an era: <see cref="StandardSafeZone"/> or <see cref="IndefiniteSafeZone"/>.
/// </summary>
[CborSerializable]
[CborUnion]
public closed partial record EraSafeZone : CborRecord;

/// <summary>
/// The era cannot end within this many slots after the ledger tip.
/// </summary>
/// <param name="Idx">The CBOR index, 0.</param>
/// <param name="Slots">The number of slots.</param>
/// <param name="SafeBeforeEpoch">An item earlier nodes used, kept as received; current nodes send [0].</param>
[CborSerializable]
[CborList]
[CborIndex(0)]
public partial record StandardSafeZone(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] ulong Slots,
    [CborOrder(2)] CborAny SafeBeforeEpoch
) : EraSafeZone;

/// <summary>
/// The era does not end: the node has no later era to move to.
/// </summary>
/// <param name="Idx">The CBOR index, 1.</param>
[CborSerializable]
[CborList]
[CborIndex(1)]
public partial record IndefiniteSafeZone(
    [CborOrder(0)] int Idx
) : EraSafeZone;

/// <summary>
/// The answer to the stake-account query: the accounts in consensus's one-item era-match wrapper, <c>[accounts]</c>.
/// </summary>
/// <param name="Accounts">The pools and rewards of the credentials asked for.</param>
[CborSerializable]
[CborList]
public partial record StakeAccountsResponse(
    [CborOrder(0)] StakeAccounts Accounts
) : CborRecord;

/// <summary>
/// The stake accounts of the credentials asked for. <see cref="Rewards"/> has an entry for every registered credential, 0 included;
/// an unregistered credential is in neither map.
/// </summary>
/// <param name="Delegations">The pool each registered credential delegates to; one that delegates to no pool is not in it.</param>
/// <param name="Rewards">The rewards of each registered credential, in lovelace.</param>
[CborSerializable]
[CborList]
public partial record StakeAccounts(
    [CborOrder(0)] Dictionary<Credential, PoolId> Delegations,
    [CborOrder(1)] Dictionary<Credential, ulong> Rewards
) : CborRecord;

/// <summary>
/// The answer to the vote-delegation query, in consensus's one-item era-match wrapper: the DRep each credential asked for delegates
/// its vote to. A credential that delegates no vote is not in it.
/// </summary>
/// <param name="DReps">The DRep of each credential.</param>
[CborSerializable]
[CborList]
public partial record VoteDelegationsResponse(
    [CborOrder(0)] Dictionary<Credential, DRep> DReps
) : CborRecord;

/// <summary>
/// The answer to the DRep-state query, in consensus's one-item era-match wrapper: the state of each registered DRep asked for.
/// </summary>
/// <param name="States">The state of each DRep, by its credential.</param>
[CborSerializable]
[CborList]
public partial record DRepStatesResponse(
    [CborOrder(0)] Dictionary<Credential, DRepState> States
) : CborRecord;

/// <summary>
/// The state of one registered DRep.
/// </summary>
/// <param name="ExpiryEpoch">The epoch after which the DRep counts as inactive, unless it votes or updates before.</param>
/// <param name="Anchor">The DRep's anchor, a list of none or one.</param>
/// <param name="Deposit">The deposit paid at registration, in lovelace.</param>
/// <param name="Delegators">The stake credentials that delegate their vote to this DRep.</param>
[CborSerializable]
[CborList]
public partial record DRepState(
    [CborOrder(0)] ulong ExpiryEpoch,
    [CborOrder(1)] CborList<Anchor> Anchor,
    [CborOrder(2)] ulong Deposit,
    [CborOrder(3)] CborList<Credential> Delegators
) : CborRecord;
