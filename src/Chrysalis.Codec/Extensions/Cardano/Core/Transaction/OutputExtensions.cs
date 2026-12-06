using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Codec.Extensions.Cardano.Core.Transaction;

/// <summary>
/// Extension methods for <see cref="TransactionOutput"/> to access output fields across eras.
/// </summary>
public static class OutputExtensions
{
    /// <summary>
    /// Gets the address bytes from the transaction output.
    /// </summary>
    /// <param name="self">The transaction output instance.</param>
    /// <returns>The address bytes.</returns>
    public static ReadOnlyMemory<byte> Address(this TransactionOutput self) => self switch
    {
        ByronTxOut byron => CborSerializer.Serialize(byron.Address),
        AlonzoTransactionOutput alonzoTxOutput => alonzoTxOutput.Address.Value,
        PostAlonzoTransactionOutput postAlonzoTxOutput => postAlonzoTxOutput.Address.Value,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionOutput))
    };

    /// <summary>
    /// Gets the value from the transaction output.
    /// </summary>
    /// <param name="self">The transaction output instance.</param>
    /// <returns>The output value.</returns>
    public static OutputValue Amount(this TransactionOutput self) => self switch
    {
        ByronTxOut byron => Lovelace.FromAmount(byron.Amount),
        AlonzoTransactionOutput alonzoTxOutput => alonzoTxOutput.Amount,
        PostAlonzoTransactionOutput postAlonzoTxOutput => postAlonzoTxOutput.Amount,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionOutput))
    };

    /// <summary>
    /// Gets the datum hash from the transaction output, if present.
    /// </summary>
    /// <param name="self">The transaction output instance.</param>
    /// <returns>The datum hash bytes, or null when the output carries no datum hash (no datum, or an inline datum).</returns>
    public static ReadOnlyMemory<byte>? DatumHash(this TransactionOutput self) => self switch
    {
        AlonzoTransactionOutput alonzoTxOutput => alonzoTxOutput.DatumHash,
        PostAlonzoTransactionOutput postAlonzoTxOutput => postAlonzoTxOutput.Datum is DatumHashOption datumHashOption ? (ReadOnlyMemory<byte>?)datumHashOption.DatumHash : null,
        ByronTxOut => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionOutput))
    };

    /// <summary>
    /// Gets the datum option from the transaction output, if present.
    /// </summary>
    /// <param name="self">The transaction output instance.</param>
    /// <returns>The datum option, or null.</returns>
    public static DatumOption? DatumOption(this TransactionOutput self) => self switch
    {
        PostAlonzoTransactionOutput postAlonzoTxOutput => postAlonzoTxOutput.Datum,
        AlonzoTransactionOutput or ByronTxOut => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionOutput))
    };

    /// <summary>
    /// Gets the script reference bytes from the transaction output, if present.
    /// </summary>
    /// <param name="self">The transaction output instance.</param>
    /// <returns>The script reference bytes, or null.</returns>
    public static ReadOnlyMemory<byte>? ScriptRef(this TransactionOutput self) => self switch
    {
        PostAlonzoTransactionOutput postAlonzoTxOutput => postAlonzoTxOutput.ScriptRef?.Value,
        AlonzoTransactionOutput or ByronTxOut => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionOutput))
    };

    /// <summary>
    /// Deserializes the inline datum from the output as <typeparamref name="T"/>.
    /// Returns default if the output has no inline datum.
    /// </summary>
    public static T? InlineDatum<T>(this TransactionOutput self) where T : ICborType => self switch
    {
        PostAlonzoTransactionOutput post => post.Datum is InlineDatumOption inline ? inline.Data.Deserialize<T>() : default,
        AlonzoTransactionOutput or ByronTxOut => default,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionOutput))
    };

    /// <summary>
    /// Gets the raw inline datum CBOR bytes from the output, stripping the tag-24 envelope.
    /// Returns null if the output has no inline datum.
    /// </summary>
    /// <remarks>Definite inline datums borrow the output's backing storage; keep it valid and unmodified while using the result.
    /// Retaining even a small slice keeps the backing storage alive; call <c>ToArray()</c> to retain the bytes independently. Indefinite byte strings are joined into owned storage.</remarks>
    public static ReadOnlyMemory<byte>? InlineDatumRaw(this TransactionOutput self) => self switch
    {
        PostAlonzoTransactionOutput post => post.Datum is InlineDatumOption inline ? (ReadOnlyMemory<byte>?)inline.Data.Value : null,
        AlonzoTransactionOutput or ByronTxOut => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionOutput))
    };
}
