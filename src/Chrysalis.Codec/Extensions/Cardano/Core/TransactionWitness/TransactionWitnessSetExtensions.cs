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
    extension(TransactionWitnessSet self)
    {
        /// <summary>
        /// Gets the VKey witness set, if present.
        /// </summary>
        public CborList<VKeyWitness>? VKeyWitnesses => self switch
        {
            AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.VKeyWitnesses,
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.VKeyWitnesses,
            DijkstraTransactionWitnessSet dijkstraTxWitnessSet => dijkstraTxWitnessSet.VKeyWitnesses,
            null => UnionRefusal.Default<CborList<VKeyWitness>?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the native script set, if present.
        /// </summary>
        public CborList<NativeScript>? NativeScripts => self switch
        {
            AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.NativeScripts,
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.NativeScripts,
            DijkstraTransactionWitnessSet dijkstraTxWitnessSet => dijkstraTxWitnessSet.NativeScripts,
            null => UnionRefusal.Default<CborList<NativeScript>?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the bootstrap witness set, if present.
        /// </summary>
        public CborList<BootstrapWitness>? BootstrapWitnesses => self switch
        {
            AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.BootstrapWitnesses,
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.BootstrapWitnesses,
            DijkstraTransactionWitnessSet dijkstraTxWitnessSet => dijkstraTxWitnessSet.BootstrapWitnesses,
            null => UnionRefusal.Default<CborList<BootstrapWitness>?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the Plutus V1 script set, if present.
        /// </summary>
        public CborList<ReadOnlyMemory<byte>>? PlutusV1Scripts => self switch
        {
            AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.PlutusV1Scripts,
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.PlutusV1Scripts,
            DijkstraTransactionWitnessSet dijkstraTxWitnessSet => dijkstraTxWitnessSet.PlutusV1Scripts,
            null => UnionRefusal.Default<CborList<ReadOnlyMemory<byte>>?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the Plutus data set, if present.
        /// </summary>
        public CborList<PlutusData>? PlutusDataSet => self switch
        {
            AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.PlutusDataSet,
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.PlutusDataSet,
            DijkstraTransactionWitnessSet dijkstraTxWitnessSet => dijkstraTxWitnessSet.PlutusDataSet,
            null => UnionRefusal.Default<CborList<PlutusData>?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the redeemers, if present.
        /// </summary>
        public Redeemers? Redeemers => self switch
        {
            AlonzoTransactionWitnessSet alonzoTxWitnessSet => alonzoTxWitnessSet.Redeemers,
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.Redeemers,
            DijkstraTransactionWitnessSet dijkstraTxWitnessSet => dijkstraTxWitnessSet.Redeemers,
            null => UnionRefusal.Default<Redeemers?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the Plutus V2 script set, if present.
        /// </summary>
        public CborList<ReadOnlyMemory<byte>>? PlutusV2Scripts => self switch
        {
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.PlutusV2Scripts,
            DijkstraTransactionWitnessSet dijkstraTxWitnessSet => dijkstraTxWitnessSet.PlutusV2Scripts,
            AlonzoTransactionWitnessSet => null,
            null => UnionRefusal.Default<CborList<ReadOnlyMemory<byte>>?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the Plutus V3 script set, if present.
        /// </summary>
        public CborList<ReadOnlyMemory<byte>>? PlutusV3Scripts => self switch
        {
            PostAlonzoTransactionWitnessSet postAlonzoTxWitnessSet => postAlonzoTxWitnessSet.PlutusV3Scripts,
            DijkstraTransactionWitnessSet dijkstraTxWitnessSet => dijkstraTxWitnessSet.PlutusV3Scripts,
            AlonzoTransactionWitnessSet => null,
            null => UnionRefusal.Default<CborList<ReadOnlyMemory<byte>>?>(nameof(TransactionWitnessSet))
        };

        /// <summary>
        /// Gets the Plutus V4 script set (key 8 of a Dijkstra witness set), if present; always null for the other eras. Experimental: its form can change until mainnet enters the Dijkstra era.
        /// </summary>
        public CborList<ReadOnlyMemory<byte>>? PlutusV4Scripts => self switch
        {
            DijkstraTransactionWitnessSet dijkstraTxWitnessSet => dijkstraTxWitnessSet.PlutusV4Scripts,
            PostAlonzoTransactionWitnessSet or AlonzoTransactionWitnessSet => null,
            null => UnionRefusal.Default<CborList<ReadOnlyMemory<byte>>?>(nameof(TransactionWitnessSet))
        };
    }
}
