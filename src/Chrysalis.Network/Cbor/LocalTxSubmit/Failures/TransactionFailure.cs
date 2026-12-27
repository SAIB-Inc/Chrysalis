using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;

namespace Chrysalis.Network.Cbor.LocalTxSubmit.Failures;

/// <summary>
/// One reason a node gave for refusing a transaction, as <see cref="RejectTx.ReadFailures"/> reads it; <see cref="CborRecord.Raw"/> holds its bytes.
/// The failures of the Conway ledger's UTXO rule that have a type of their own derive from <see cref="UtxoFailure"/>, which writes back the one it read; any other is an <see cref="UnknownFailure"/>.
/// </summary>
public abstract record TransactionFailure : CborRecord
{
    // One item of the ledger's list of failures, the rule's failure inside the rules that ran it: [1, [0, failure]] for UTXO
    // (cardano-ledger-conway 1.25.0.0, Rules/Ledger.hs:247-256 and Rules/Utxow.hs:238-256). Another era's failure is not read.
    internal static TransactionFailure ReadOne(ReadOnlyMemory<byte> failure, Era era)
    {
        try
        {
            if (era == Era.Conway)
            {
                return failure.Span switch
                {
                    [0x82, 0x01, 0x82, 0x00, ..] => CborSerializer.Deserialize<UtxoFailure>(failure[4..]),
                    _ => new UnknownFailure(era) { Raw = failure },
                };
            }
        }
        catch (CborDecodeException)
        {
            // Kept whole below, beside its neighbours: a tag or a shape this version does not know.
        }
        return new UnknownFailure(era) { Raw = failure };
    }
}

/// <summary>The transaction is for another era than the node's ledger is in.</summary>
/// <param name="TransactionEra">The era the transaction was submitted for.</param>
/// <param name="LedgerEra">The era the node's ledger is in. An era newer than <see cref="Era"/> knows is a number without a name.</param>
public record EraMismatch(Era TransactionEra, Era LedgerEra) : TransactionFailure;

/// <summary>A failure this version does not type, or cannot read: <see cref="CborRecord.Raw"/> holds it whole as the node sent it, in the wrappers of the rules that ran it.</summary>
/// <param name="Era">The era of the ledger that refused the transaction, a number without a name when it is newer than the <c>Era</c> enum knows;
/// null when the reason as a whole could not be read, and <see cref="CborRecord.Raw"/> is then the whole reason.</param>
public record UnknownFailure(Era? Era) : TransactionFailure;
