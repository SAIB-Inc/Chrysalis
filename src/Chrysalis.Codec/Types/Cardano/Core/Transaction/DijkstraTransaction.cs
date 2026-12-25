using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Types.Cardano.Core.Transaction;

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: a submitted Dijkstra transaction, <c>[body, witness set, auxiliary data / nil]</c>.</summary>
[CborSerializable]
[CborList]
public readonly partial record struct DijkstraTransaction : ICborType
{
    [CborOrder(0)] public partial DijkstraTransactionBody Body { get; }
    [CborOrder(1)] public partial DijkstraTransactionWitnessSet Witnesses { get; }
    [CborOrder(2), CborNullable] public partial AuxiliaryData? AuxiliaryData { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: the older submitted form, <c>[body, witness set, true, auxiliary data / nil]</c>; the flag must be <c>true</c>.</summary>
[CborSerializable]
[CborList]
public readonly partial record struct DijkstraLegacyTransaction : ICborType
{
    [CborOrder(0)] public partial DijkstraTransactionBody Body { get; }
    [CborOrder(1)] public partial DijkstraTransactionWitnessSet Witnesses { get; }
    [CborOrder(2)] public partial bool IsValid { get; }
    [CborOrder(3), CborNullable] public partial AuxiliaryData? AuxiliaryData { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: a Dijkstra transaction body: Conway's keys with 14 as the guards, and keys 23 to 27.</summary>
[CborSerializable]
[CborMap]
public readonly partial record struct DijkstraTransactionBody : ICborType
{
    [CborProperty(0)] public partial CborList<TransactionInput> Inputs { get; }
    [CborProperty(1)] public partial CborList<TransactionOutput> Outputs { get; }
    [CborProperty(2)] public partial ulong Fee { get; }
    [CborProperty(3)] public partial ulong? TimeToLive { get; }
    [CborProperty(4)] public partial CborList<Certificate>? Certificates { get; }
    [CborProperty(5)] public partial Withdrawals? Withdrawals { get; }
    [CborProperty(7)] public partial Hash32? AuxiliaryDataHash { get; }
    [CborProperty(8)] public partial ulong? ValidityIntervalStart { get; }
    [CborProperty(9)] public partial MultiAssetMint? Mint { get; }
    [CborProperty(11)] public partial Hash32? ScriptDataHash { get; }
    [CborProperty(13)] public partial CborList<TransactionInput>? Collateral { get; }
    [CborProperty(14)] public partial CborList<Guard>? Guards { get; }
    [CborProperty(15)] public partial int? NetworkId { get; }
    [CborProperty(16)] public partial TransactionOutput? CollateralReturn { get; }
    [CborProperty(17)] public partial ulong? TotalCollateral { get; }
    [CborProperty(18)] public partial CborList<TransactionInput>? ReferenceInputs { get; }
    [CborProperty(19)] public partial VotingProcedures? VotingProcedures { get; }
    [CborProperty(20)] public partial CborList<ProposalProcedure>? ProposalProcedures { get; }
    [CborProperty(21)] public partial ulong? TreasuryValue { get; }
    [CborProperty(22)] public partial ulong? Donation { get; }
    [CborProperty(23)] public partial CborList<DijkstraSubTransaction>? SubTransactions { get; }

    /// <summary>The required top-level guards (key 24). Each read builds a new <see cref="Dictionary{TKey, TValue}"/> (it allocates): the map holds <c>nil</c> values, which <c>CborMap</c> cannot enumerate.</summary>
    [CborProperty(24)] public partial Dictionary<Credential, RequiredGuardDatum>? RequiredTopLevelGuards { get; }
    [CborProperty(25)] public partial CborMap<RewardAccount, ulong>? DirectDeposits { get; }
    [CborProperty(26)] public partial CborMap<RewardAccount, AccountBalanceInterval>? AccountBalanceIntervals { get; }
    [CborProperty(27)] public partial CborMap<RewardAccount, AccountBalanceInterval>? StartingAccountBalanceIntervals { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: a sub-transaction, <c>[sub body, witness set, auxiliary data / nil]</c>.</summary>
[CborSerializable]
[CborList]
public readonly partial record struct DijkstraSubTransaction : ICborType
{
    [CborOrder(0)] public partial DijkstraSubTransactionBody Body { get; }
    [CborOrder(1)] public partial DijkstraTransactionWitnessSet Witnesses { get; }
    [CborOrder(2), CborNullable] public partial AuxiliaryData? AuxiliaryData { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: the body of a sub-transaction: nineteen keys (no fee, collateral, sub-transactions or starting intervals).</summary>
[CborSerializable]
[CborMap]
public readonly partial record struct DijkstraSubTransactionBody : ICborType
{
    [CborProperty(0)] public partial CborList<TransactionInput> Inputs { get; }
    [CborProperty(1)] public partial CborList<TransactionOutput> Outputs { get; }
    [CborProperty(3)] public partial ulong? TimeToLive { get; }
    [CborProperty(4)] public partial CborList<Certificate>? Certificates { get; }
    [CborProperty(5)] public partial Withdrawals? Withdrawals { get; }
    [CborProperty(7)] public partial Hash32? AuxiliaryDataHash { get; }
    [CborProperty(8)] public partial ulong? ValidityIntervalStart { get; }
    [CborProperty(9)] public partial MultiAssetMint? Mint { get; }
    [CborProperty(11)] public partial Hash32? ScriptDataHash { get; }
    [CborProperty(14)] public partial CborList<Guard>? Guards { get; }
    [CborProperty(15)] public partial int? NetworkId { get; }
    [CborProperty(18)] public partial CborList<TransactionInput>? ReferenceInputs { get; }
    [CborProperty(19)] public partial VotingProcedures? VotingProcedures { get; }
    [CborProperty(20)] public partial CborList<ProposalProcedure>? ProposalProcedures { get; }
    [CborProperty(21)] public partial ulong? TreasuryValue { get; }
    [CborProperty(22)] public partial ulong? Donation { get; }

    /// <summary>The required top-level guards (key 24). Each read builds a new <see cref="Dictionary{TKey, TValue}"/> (it allocates), as on <see cref="DijkstraTransactionBody"/>.</summary>
    [CborProperty(24)] public partial Dictionary<Credential, RequiredGuardDatum>? RequiredTopLevelGuards { get; }
    [CborProperty(25)] public partial CborMap<RewardAccount, ulong>? DirectDeposits { get; }
    [CborProperty(26)] public partial CborMap<RewardAccount, AccountBalanceInterval>? AccountBalanceIntervals { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: a guard, either an address key hash or a credential.</summary>
[CborSerializable]
[CborUnion]
public readonly partial union Guard(GuardKeyHash, Credential) : ICborType;

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: the key-hash form of a <see cref="Guard"/>, written as a bare byte string. The generator takes no <c>KeyHash</c> as a union case, so the bytes are held here.</summary>
[CborSerializable]
public readonly partial record struct GuardKeyHash : ICborType
{
    [CborOrder(0)] public partial ReadOnlyMemory<byte> Hash { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: the value of a required top-level guard, a datum or <c>nil</c>. The generator has no map with <c>nil</c> values, so the nil sits in this wrapper (written as the bare datum or <c>nil</c>).</summary>
[CborSerializable]
public readonly partial record struct RequiredGuardDatum : ICborType
{
    [CborOrder(0), CborNullable] public partial PlutusData? Datum { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: an account balance interval: two bounds (one may be <c>nil</c>) or one exact amount.</summary>
[CborSerializable]
[CborUnion]
public readonly partial union AccountBalanceInterval(AccountBalanceBounds, AccountBalanceExact) : ICborType;

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: <c>[inclusive lower bound, exclusive upper bound]</c>, at most one of them <c>nil</c>.</summary>
[CborSerializable]
[CborList]
public readonly partial record struct AccountBalanceBounds : ICborType
{
    [CborOrder(0), CborNullable] public partial ulong? InclusiveLowerBound { get; }
    [CborOrder(1), CborNullable] public partial ulong? ExclusiveUpperBound { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: an exact balance, one coin amount.</summary>
[CborSerializable]
public readonly partial record struct AccountBalanceExact : ICborType
{
    [CborOrder(0)] public partial ulong Amount { get; }
}
