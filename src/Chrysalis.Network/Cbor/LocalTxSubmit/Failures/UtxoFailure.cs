using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Network.Cbor.LocalTxSubmit.Failures;

/// <summary>
/// A failure of the Conway ledger's UTXO rule, which checks the transaction's inputs, outputs, fee, size, validity interval and collateral.
/// Each case is named after the ledger's constructor, without a <c>Babbage</c> prefix or a <c>UTxO</c> suffix, and read in the ledger's wire form
/// (cardano-ledger-conway 1.25.0.0, Rules/Utxo.hs:327-349), and writes back the item it read. Tags 0 (a failure of the UTXOS rule, which runs
/// the scripts), 9 (which no rule raises since Babbage) and 22 (raised only below protocol version 11) are not typed: they read as
/// <see cref="UnknownFailure"/>.
/// </summary>
[CborSerializable]
[CborUnion]
public abstract partial record UtxoFailure : TransactionFailure;

/// <summary>Inputs of the transaction that are not in the UTxO, as when one is spent already (the ledger's <c>BadInputsUTxO</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 1.</param>
/// <param name="Inputs">The inputs that are not in the UTxO.</param>
[CborSerializable]
[CborList]
[CborIndex(1)]
public partial record BadInputs(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] CborList<TransactionInput> Inputs
) : UtxoFailure;

/// <summary>The current slot is outside the transaction's validity interval (the ledger's <c>OutsideValidityIntervalUTxO</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 2.</param>
/// <param name="Interval">The transaction's validity interval.</param>
/// <param name="Slot">The current slot.</param>
[CborSerializable]
[CborList]
[CborIndex(2)]
public partial record OutsideValidityInterval(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] ValidityInterval Interval,
    [CborOrder(2)] ulong Slot
) : UtxoFailure;

/// <summary>The transaction is larger than the protocol parameters allow (the ledger's <c>MaxTxSizeUTxO</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 3.</param>
/// <param name="Supplied">The transaction's size in bytes.</param>
/// <param name="Expected">The largest size allowed, the protocol parameter <c>MaxTransactionSize</c>.</param>
[CborSerializable]
[CborList]
[CborIndex(3)]
public partial record MaxTxSize(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] ulong Supplied,
    [CborOrder(2)] ulong Expected
) : UtxoFailure;

/// <summary>The transaction spends no input (the ledger's <c>InputSetEmptyUTxO</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 4.</param>
[CborSerializable]
[CborList]
[CborIndex(4)]
public partial record InputSetEmpty(
    [CborOrder(0)] int Idx
) : UtxoFailure;

/// <summary>The fee is smaller than the transaction needs (the ledger's <c>FeeTooSmallUTxO</c>); the wire gives the smallest fee first.</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 5.</param>
/// <param name="Expected">The smallest fee the transaction needs, in lovelace.</param>
/// <param name="Supplied">The fee the transaction pays, in lovelace.</param>
[CborSerializable]
[CborList]
[CborIndex(5)]
public partial record FeeTooSmall(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] ulong Expected,
    [CborOrder(2)] ulong Supplied
) : UtxoFailure;

/// <summary>The value the transaction consumes is not the value it produces (the ledger's <c>ValueNotConservedUTxO</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 6.</param>
/// <param name="Consumed">The value the transaction consumes.</param>
/// <param name="Produced">The value the transaction produces.</param>
[CborSerializable]
[CborList]
[CborIndex(6)]
public partial record ValueNotConserved(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] OutputValue Consumed,
    [CborOrder(2)] OutputValue Produced
) : UtxoFailure;

/// <summary>Outputs of the transaction pay to addresses of another network (the ledger's <c>WrongNetwork</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 7.</param>
/// <param name="Expected">The node's network id: 0 for a test network, 1 for mainnet.</param>
/// <param name="Addresses">The addresses whose network id is another.</param>
[CborSerializable]
[CborList]
[CborIndex(7)]
public partial record WrongNetwork(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] int Expected,
    [CborOrder(2)] CborList<AddressBytes> Addresses
) : UtxoFailure;

/// <summary>The transaction withdraws from reward accounts of another network (the ledger's <c>WrongNetworkWithdrawal</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 8.</param>
/// <param name="Expected">The node's network id: 0 for a test network, 1 for mainnet.</param>
/// <param name="Accounts">The reward accounts whose network id is another.</param>
[CborSerializable]
[CborList]
[CborIndex(8)]
public partial record WrongNetworkWithdrawal(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] int Expected,
    [CborOrder(2)] CborList<RewardAccount> Accounts
) : UtxoFailure;

/// <summary>Outputs to Byron addresses whose attributes are too large (the ledger's <c>OutputBootAddrAttrsTooBig</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 10.</param>
/// <param name="Outputs">The outputs at fault.</param>
[CborSerializable]
[CborList]
[CborIndex(10)]
public partial record OutputBootAddrAttrsTooBig(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] CborList<TransactionOutput> Outputs
) : UtxoFailure;

/// <summary>Outputs whose value is larger than the protocol parameters allow (the ledger's <c>OutputTooBigUTxO</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 11.</param>
/// <param name="Outputs">Each output at fault, with its value's size and the largest allowed.</param>
[CborSerializable]
[CborList]
[CborIndex(11)]
public partial record OutputTooBig(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] CborList<OversizedOutput> Outputs
) : UtxoFailure;

/// <summary>The collateral is less than the fee requires (the ledger's <c>InsufficientCollateral</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 12.</param>
/// <param name="Supplied">The collateral's balance in lovelace, which can be negative.</param>
/// <param name="Expected">The collateral the fee requires, in lovelace.</param>
[CborSerializable]
[CborList]
[CborIndex(12)]
public partial record InsufficientCollateral(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] long Supplied,
    [CborOrder(2)] ulong Expected
) : UtxoFailure;

/// <summary>Collateral inputs locked by a script, where collateral must be locked by a key (the ledger's <c>ScriptsNotPaidUTxO</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 13.</param>
/// <param name="Utxos">The inputs at fault, each with the output it spends.</param>
[CborSerializable]
[CborList]
[CborIndex(13)]
public partial record ScriptsNotPaid(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] CborMap<TransactionInput, TransactionOutput> Utxos
) : UtxoFailure;

/// <summary>The transaction's scripts may use more than a transaction is allowed (the ledger's <c>ExUnitsTooBigUTxO</c>); the wire gives the limit first.</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 14.</param>
/// <param name="Expected">The most a transaction may use, the protocol parameter <c>MaxTxExUnits</c>.</param>
/// <param name="Supplied">The units the transaction's redeemers declare, summed.</param>
[CborSerializable]
[CborList]
[CborIndex(14)]
public partial record ExUnitsTooBig(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] ExUnits Expected,
    [CborOrder(2)] ExUnits Supplied
) : UtxoFailure;

/// <summary>The collateral holds assets other than ada (the ledger's <c>CollateralContainsNonADA</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 15.</param>
/// <param name="Balance">The collateral inputs' value, summed, or the collateral return's value when only the return holds assets other than ada.</param>
[CborSerializable]
[CborList]
[CborIndex(15)]
public partial record CollateralContainsNonAda(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] OutputValue Balance
) : UtxoFailure;

/// <summary>The network id in the transaction body is another network's (the ledger's <c>WrongNetworkInTxBody</c>); the wire gives the node's first.</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 16.</param>
/// <param name="Expected">The node's network id: 0 for a test network, 1 for mainnet.</param>
/// <param name="Supplied">The network id in the transaction body.</param>
[CborSerializable]
[CborList]
[CborIndex(16)]
public partial record WrongNetworkInTxBody(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] int Expected,
    [CborOrder(2)] int Supplied
) : UtxoFailure;

/// <summary>A slot of the transaction lies beyond the range in which the node can yet turn slots into time (the ledger's <c>OutsideForecast</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 17.</param>
/// <param name="Slot">The slot outside that range.</param>
[CborSerializable]
[CborList]
[CborIndex(17)]
public partial record OutsideForecast(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] ulong Slot
) : UtxoFailure;

/// <summary>The transaction has more collateral inputs than the protocol parameters allow (the ledger's <c>TooManyCollateralInputs</c>); the wire gives the limit first.</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 18.</param>
/// <param name="Expected">The most collateral inputs allowed, the protocol parameter <c>MaxCollateralInputs</c>.</param>
/// <param name="Supplied">The number of collateral inputs.</param>
[CborSerializable]
[CborList]
[CborIndex(18)]
public partial record TooManyCollateralInputs(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] ulong Expected,
    [CborOrder(2)] ulong Supplied
) : UtxoFailure;

/// <summary>The transaction runs scripts but has no collateral input (the ledger's <c>NoCollateralInputs</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 19.</param>
[CborSerializable]
[CborList]
[CborIndex(19)]
public partial record NoCollateralInputs(
    [CborOrder(0)] int Idx
) : UtxoFailure;

/// <summary>The collateral is not the total collateral the transaction body declares (the ledger's <c>IncorrectTotalCollateralField</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 20.</param>
/// <param name="Supplied">The collateral provided, in lovelace, which can be negative.</param>
/// <param name="Expected">The total collateral the transaction body declares, in lovelace.</param>
[CborSerializable]
[CborList]
[CborIndex(20)]
public partial record IncorrectTotalCollateralField(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] long Supplied,
    [CborOrder(2)] ulong Expected
) : UtxoFailure;

/// <summary>Outputs that hold less ada than they need (the ledger's <c>BabbageOutputTooSmallUTxO</c>).</summary>
/// <param name="Idx">The failure's tag in the UTXO rule, always 21.</param>
/// <param name="Outputs">Each output at fault, with the least ada it needs.</param>
[CborSerializable]
[CborList]
[CborIndex(21)]
public partial record OutputTooSmall(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] CborList<UndersizedOutput> Outputs
) : UtxoFailure;

/// <summary>
/// A transaction's validity interval: each bound is an empty list when the transaction sets none, else a list of one slot
/// (cardano-ledger-allegra 1.11.0.0, Scripts.hs:155-159; cardano-ledger-binary 1.10.2.0, Encoding/Encoder.hs:331-334).
/// </summary>
/// <param name="InvalidBefore">The first slot in which the transaction is valid, or no item.</param>
/// <param name="InvalidHereafter">The first slot in which the transaction is no longer valid, or no item.</param>
[CborSerializable]
[CborList]
public partial record ValidityInterval(
    [CborOrder(0)] CborList<ulong> InvalidBefore,
    [CborOrder(1)] CborList<ulong> InvalidHereafter
) : CborRecord;

/// <summary>An output whose value is too large, as <see cref="OutputTooBig"/> lists it.</summary>
/// <param name="Supplied">The size of the output's value in bytes.</param>
/// <param name="Expected">The largest size allowed, the protocol parameter <c>MaxValueSize</c>.</param>
/// <param name="Output">The output.</param>
[CborSerializable]
[CborList]
public partial record OversizedOutput(
    [CborOrder(0)] long Supplied,
    [CborOrder(1)] long Expected,
    [CborOrder(2)] TransactionOutput Output
) : CborRecord;

/// <summary>An output that holds too little ada, as <see cref="OutputTooSmall"/> lists it.</summary>
/// <param name="Output">The output.</param>
/// <param name="Expected">The least ada the output needs, in lovelace.</param>
[CborSerializable]
[CborList]
public partial record UndersizedOutput(
    [CborOrder(0)] TransactionOutput Output,
    [CborOrder(1)] ulong Expected
) : CborRecord;
