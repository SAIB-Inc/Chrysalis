using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for <see cref="TransactionWitnessSet"/> to access witness components.
/// </summary>
public static class TransactionWitnessSetExtensions
{
    /// <summary>
    /// Transaction witness set accessors across eras.
    /// </summary>
    /// <param name="self">The transaction witness set instance.</param>
    extension(TransactionWitnessSet self)
    {
        /// <summary>
        /// Gets the VKey witness set, if present.
        /// </summary>
        /// <value>The VKey witnesses, or null.</value>
        public CborList<VKeyWitness>? VKeyWitnessSet => self switch
        {
            AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.VKeyWitnesses,
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.VKeyWitnesses,
            null => UnionRefusal.Default<CborList<VKeyWitness>?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the native script set, if present.
        /// </summary>
        /// <value>The native scripts, or null.</value>
        public CborList<NativeScript>? NativeScriptSet => self switch
        {
            AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.NativeScripts,
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.NativeScripts,
            null => UnionRefusal.Default<CborList<NativeScript>?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the bootstrap witness set, if present.
        /// </summary>
        /// <value>The bootstrap witnesses, or null.</value>
        public CborList<BootstrapWitness>? BootstrapWitnessSet => self switch
        {
            AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.BootstrapWitnesses,
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.BootstrapWitnesses,
            null => UnionRefusal.Default<CborList<BootstrapWitness>?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the Plutus V1 script set, if present.
        /// </summary>
        /// <value>The Plutus V1 scripts, or null.</value>
        public CborList<ReadOnlyMemory<byte>>? PlutusV1ScriptSet => self switch
        {
            AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.PlutusV1Scripts,
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.PlutusV1Scripts,
            null => UnionRefusal.Default<CborList<ReadOnlyMemory<byte>>?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the Plutus data set, if present.
        /// </summary>
        /// <value>The Plutus data items, or null.</value>
        public CborList<PlutusData>? PlutusDataSet => self switch
        {
            AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.PlutusDataSet,
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.PlutusDataSet,
            null => UnionRefusal.Default<CborList<PlutusData>?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the redeemers, if present.
        /// </summary>
        /// <value>The redeemers, or null.</value>
        public Redeemers? Redeemers => self switch
        {
            AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.Redeemers,
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.Redeemers,
            null => UnionRefusal.Default<Redeemers?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the Plutus V2 script set, if present.
        /// </summary>
        /// <value>The Plutus V2 scripts, or null.</value>
        public CborList<ReadOnlyMemory<byte>>? PlutusV2ScriptSet => self switch
        {
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.PlutusV2Scripts,
            AlonzoTransactionWitnessSet => null,
            null => UnionRefusal.Default<CborList<ReadOnlyMemory<byte>>?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the Plutus V3 script set, if present.
        /// </summary>
        /// <value>The Plutus V3 scripts, or null.</value>
        public CborList<ReadOnlyMemory<byte>>? PlutusV3ScriptSet => self switch
        {
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.PlutusV3Scripts,
            AlonzoTransactionWitnessSet => null,
            null => UnionRefusal.Default<CborList<ReadOnlyMemory<byte>>?>(nameof(TransactionWitnessSet))
        };
    }
}
