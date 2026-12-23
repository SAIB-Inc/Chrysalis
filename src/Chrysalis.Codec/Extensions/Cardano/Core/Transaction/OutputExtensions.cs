using System.Diagnostics.CodeAnalysis;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for <see cref="TransactionOutput"/> to access output fields across eras.
/// </summary>
public static class OutputExtensions
{
    /// <summary>
    /// Transaction output accessors across eras.
    /// </summary>
    /// <param name="self">The transaction output instance.</param>
    extension(TransactionOutput self)
    {
        /// <summary>
        /// Gets the address bytes from the transaction output.
        /// </summary>
        /// <value>The address bytes.</value>
        public ReadOnlyMemory<byte> Address => self switch
        {
            ByronTxOut byron => CborSerializer.Serialize(byron.Address),
            AlonzoTransactionOutput alonzoTxOutput => alonzoTxOutput.Address.Value,
            PostAlonzoTransactionOutput postAlonzoTxOutput => postAlonzoTxOutput.Address.Value,
            null => UnionRefusal.Default<ReadOnlyMemory<byte>>(nameof(TransactionOutput))
        };

        /// <summary>
        /// Gets the value from the transaction output.
        /// </summary>
        /// <value>The output value.</value>
        public OutputValue Amount => self switch
        {
            ByronTxOut byron => Lovelace.Create(byron.Amount),
            AlonzoTransactionOutput alonzoTxOutput => alonzoTxOutput.Amount,
            PostAlonzoTransactionOutput postAlonzoTxOutput => postAlonzoTxOutput.Amount,
            null => UnionRefusal.Default<OutputValue>(nameof(TransactionOutput))
        };

        /// <summary>
        /// Gets the datum hash from the transaction output, if present.
        /// </summary>
        /// <value>The datum hash bytes, or null when the output carries no datum hash (no datum, or an inline datum).</value>
        public DatumHash? DatumHash => self switch
        {
            AlonzoTransactionOutput alonzoTxOutput => alonzoTxOutput.DatumHash,
            PostAlonzoTransactionOutput postAlonzoTxOutput => postAlonzoTxOutput.Datum is DatumHashOption datumHashOption ? datumHashOption.DatumHash : null,
            ByronTxOut => null,
            null => UnionRefusal.Default<DatumHash?>(nameof(TransactionOutput))
        };

        /// <summary>
        /// Gets the datum option from the transaction output, if present.
        /// </summary>
        /// <value>The datum option (for a list-form output that carries a datum hash, a hash option built anew on each read), or null.</value>
        public DatumOption? DatumOption => self switch
        {
            PostAlonzoTransactionOutput postAlonzoTxOutput => postAlonzoTxOutput.Datum,
            AlonzoTransactionOutput alonzoTxOutput => alonzoTxOutput.DatumHash is { } datumHash ? DatumHashOption.Create(datumHash) : null,
            ByronTxOut => null,
            null => UnionRefusal.Default<DatumOption?>(nameof(TransactionOutput))
        };

        /// <summary>
        /// Gets the script reference bytes from the transaction output, if present.
        /// </summary>
        /// <value>The script reference bytes, or null.</value>
        public ReadOnlyMemory<byte>? ScriptRef => self switch
        {
            PostAlonzoTransactionOutput postAlonzoTxOutput => postAlonzoTxOutput.ScriptRef?.Value,
            AlonzoTransactionOutput or ByronTxOut => null,
            null => UnionRefusal.Default<ReadOnlyMemory<byte>?>(nameof(TransactionOutput))
        };

        /// <summary>
        /// Gets the raw inline datum CBOR bytes from the output, stripping the tag-24 envelope.
        /// Returns null if the output has no inline datum.
        /// </summary>
        /// <remarks>Definite inline datums borrow the output's backing storage; keep it valid and unmodified while using the result.
        /// Retaining even a small slice keeps the backing storage alive; call <c>ToArray()</c> to retain the bytes independently. Indefinite byte strings are joined into owned storage.</remarks>
        /// <value>The inline datum bytes, or null if the output has none.</value>
        public ReadOnlyMemory<byte>? InlineDatumRaw => self switch
        {
            PostAlonzoTransactionOutput post => post.Datum is InlineDatumOption inline ? (ReadOnlyMemory<byte>?)inline.Data.Value : null,
            AlonzoTransactionOutput or ByronTxOut => null,
            null => UnionRefusal.Default<ReadOnlyMemory<byte>?>(nameof(TransactionOutput))
        };
    }

    /// <summary>
    /// Deserializes the inline datum from the output as <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The type of the datum.</typeparam>
    /// <param name="self">The transaction output.</param>
    /// <param name="datum">The datum, or default if the output has no inline datum.</param>
    /// <returns><see langword="true"/> if the output has an inline datum; otherwise <see langword="false"/>.</returns>
    public static bool TryGetInlineDatum<T>(this TransactionOutput self, [MaybeNullWhen(false)] out T datum) where T : ICborType
    {
        if (self.InlineDatumRaw is not { } raw)
        {
            datum = default;
            return false;
        }

        datum = CborSerializer.Deserialize<T>(raw);
        return true;
    }
}
