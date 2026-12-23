using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Byron;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for Byron-era block types to access block properties.
/// </summary>
public static class ByronBlockExtensions
{
    extension(ByronMainBlock self)
    {
        /// <summary>
        /// Gets the previous block hash from a Byron main block.
        /// </summary>
        public BlockHash PrevBlock => self.Header.PrevBlock;

        /// <summary>
        /// Gets the epoch number from a Byron main block.
        /// </summary>
        public ulong Epoch => self.Header.ConsensusData.SlotId.Epoch;

        /// <summary>
        /// Gets the slot number within the epoch from a Byron main block.
        /// </summary>
        public ulong SlotInEpoch => self.Header.ConsensusData.SlotId.Slot;
    }

    extension(ByronEbBlock self)
    {
        /// <summary>
        /// Gets the previous block hash from a Byron epoch boundary block.
        /// </summary>
        public BlockHash PrevBlock => self.Header.PrevBlock;

        /// <summary>
        /// Gets the epoch number from a Byron epoch boundary block.
        /// </summary>
        public ulong Epoch => self.Header.ConsensusData.Epoch;
    }
}
