using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Byron;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for Byron-era block types to access block properties.
/// </summary>
public static class ByronBlockExtensions
{
    /// <summary>
    /// Byron main block accessors.
    /// </summary>
    /// <param name="self">The Byron main block instance.</param>
    extension(ByronMainBlock self)
    {
        /// <summary>
        /// Gets the protocol magic number from a Byron main block.
        /// </summary>
        /// <value>The protocol magic number.</value>
        public ulong ProtocolMagic => self.Header.ProtocolMagic;

        /// <summary>
        /// Gets the previous block hash from a Byron main block.
        /// </summary>
        /// <value>The previous block hash.</value>
        public BlockHash PrevBlock => self.Header.PrevBlock;

        /// <summary>
        /// Gets the epoch number from a Byron main block.
        /// </summary>
        /// <value>The epoch number.</value>
        public ulong Epoch => self.Header.ConsensusData.SlotId.Epoch;

        /// <summary>
        /// Gets the slot number within the epoch from a Byron main block.
        /// </summary>
        /// <value>The slot number within the epoch.</value>
        public ulong SlotInEpoch => self.Header.ConsensusData.SlotId.Slot;

        /// <summary>
        /// Gets the Byron transactions from a Byron main block.
        /// </summary>
        /// <value>The Byron transaction payloads.</value>
        public CborList<ByronTxPayload> ByronTransactions => self.Body.TxPayload;
    }

    /// <summary>
    /// Byron epoch boundary block accessors.
    /// </summary>
    /// <param name="self">The Byron epoch boundary block instance.</param>
    extension(ByronEbBlock self)
    {
        /// <summary>
        /// Gets the protocol magic number from a Byron epoch boundary block.
        /// </summary>
        /// <value>The protocol magic number.</value>
        public ulong ProtocolMagic => self.Header.ProtocolMagic;

        /// <summary>
        /// Gets the previous block hash from a Byron epoch boundary block.
        /// </summary>
        /// <value>The previous block hash.</value>
        public BlockHash PrevBlock => self.Header.PrevBlock;

        /// <summary>
        /// Gets the epoch number from a Byron epoch boundary block.
        /// </summary>
        /// <value>The epoch number.</value>
        public ulong Epoch => self.Header.ConsensusData.Epoch;
    }
}
