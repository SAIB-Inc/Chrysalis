using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using CBootstrapWitness = Chrysalis.Codec.Types.Cardano.Core.TransactionWitness.BootstrapWitness;
using CVKeyWitness = Chrysalis.Codec.Types.Cardano.Core.TransactionWitness.VKeyWitness;

namespace Chrysalis.Codec.Extensions.Cardano.Core.TransactionWitness;

/// <summary>
/// Extension methods for <see cref="TransactionWitnessSet"/> to access witness components.
/// </summary>
public static class TransactionWitnessSetExtensions
{
    /// <summary>
    /// Gets the VKey witness set, if present.
    /// </summary>
    /// <param name="self">The transaction witness set instance.</param>
    /// <returns>The VKey witnesses, or null.</returns>
    public static IEnumerable<CVKeyWitness>? VKeyWitnessSet(this TransactionWitnessSet self) => self switch
    {
        AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.VKeyWitnesses,
        PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.VKeyWitnesses,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionWitnessSet))
    };

    /// <summary>
    /// Gets the native script set, if present.
    /// </summary>
    /// <param name="self">The transaction witness set instance.</param>
    /// <returns>The native scripts, or null.</returns>
    public static IEnumerable<NativeScript>? NativeScriptSet(this TransactionWitnessSet self) => self switch
    {
        AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.NativeScripts,
        PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.NativeScripts,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionWitnessSet))
    };

    /// <summary>
    /// Gets the bootstrap witness set, if present.
    /// </summary>
    /// <param name="self">The transaction witness set instance.</param>
    /// <returns>The bootstrap witnesses, or null.</returns>
    public static IEnumerable<CBootstrapWitness>? BootstrapWitnessSet(this TransactionWitnessSet self) => self switch
    {
        AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.BootstrapWitnesses,
        PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.BootstrapWitnesses,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionWitnessSet))
    };

    /// <summary>
    /// Gets the Plutus V1 script set, if present.
    /// </summary>
    /// <param name="self">The transaction witness set instance.</param>
    /// <returns>The Plutus V1 scripts, or null.</returns>
    public static IEnumerable<ReadOnlyMemory<byte>>? PlutusV1ScriptSet(this TransactionWitnessSet self) => self switch
    {
        AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.PlutusV1Scripts,
        PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.PlutusV1Scripts,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionWitnessSet))
    };

    /// <summary>
    /// Gets the Plutus data set, if present.
    /// </summary>
    /// <param name="self">The transaction witness set instance.</param>
    /// <returns>The Plutus data items, or null.</returns>
    public static IEnumerable<PlutusData>? PlutusDataSet(this TransactionWitnessSet self) => self switch
    {
        AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.PlutusDataSet,
        PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.PlutusDataSet,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionWitnessSet))
    };

    /// <summary>
    /// Gets the redeemers, if present.
    /// </summary>
    /// <param name="self">The transaction witness set instance.</param>
    /// <returns>The redeemers, or null.</returns>
    public static Redeemers? Redeemers(this TransactionWitnessSet self) => self switch
    {
        AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.Redeemers,
        PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.Redeemers,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionWitnessSet))
    };

    /// <summary>
    /// Gets the Plutus V2 script set, if present.
    /// </summary>
    /// <param name="self">The transaction witness set instance.</param>
    /// <returns>The Plutus V2 scripts, or null.</returns>
    public static IEnumerable<ReadOnlyMemory<byte>>? PlutusV2ScriptSet(this TransactionWitnessSet self) => self switch
    {
        PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.PlutusV2Scripts,
        AlonzoTransactionWitnessSet => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionWitnessSet))
    };

    /// <summary>
    /// Gets the Plutus V3 script set, if present.
    /// </summary>
    /// <param name="self">The transaction witness set instance.</param>
    /// <returns>The Plutus V3 scripts, or null.</returns>
    public static IEnumerable<ReadOnlyMemory<byte>>? PlutusV3ScriptSet(this TransactionWitnessSet self) => self switch
    {
        PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.PlutusV3Scripts,
        AlonzoTransactionWitnessSet => null,
        null => throw CborUnionWire.Uninitialized(nameof(TransactionWitnessSet))
    };
}
