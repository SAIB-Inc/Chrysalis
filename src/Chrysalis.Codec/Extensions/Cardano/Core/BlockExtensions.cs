using CBlock = Chrysalis.Codec.Types.Cardano.Core.Block;
using Chrysalis.Codec.Extensions.Cardano.Core.Header;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Extensions.Cardano.Core;

/// <summary>
/// Extension methods for <see cref="CBlock"/> to access block components across eras.
/// </summary>
public static class BlockExtensions
{
    /// <summary>
    /// Gets the slot number from any block era.
    /// </summary>
    /// <param name="self">The block instance.</param>
    /// <returns>The absolute slot number.</returns>
    public static ulong Slot(this CBlock self) => self switch
    {
        ByronMainBlock byron => byron.Header.ConsensusData.ToAbsoluteSlot(),
        ByronEbBlock ebb => ebb.Header.ConsensusData.ToAbsoluteSlot(),
        AlonzoCompatibleBlock or BabbageBlock or ConwayBlock => self.Header().HeaderBody.Slot(),
        null => throw CborUnionWire.Uninitialized(nameof(Block))
    };

    /// <summary>
    /// Gets the block height (block number) from any block era.
    /// Byron EBBs return 0 as they don't have block numbers.
    /// </summary>
    /// <param name="self">The block instance.</param>
    /// <returns>The block height.</returns>
    public static ulong Height(this CBlock self) => self switch
    {
        ByronMainBlock byron => byron.Header.ConsensusData.Difficulty.FirstOrDefault(),
        ByronEbBlock => 0,
        AlonzoCompatibleBlock or BabbageBlock or ConwayBlock => self.Header().HeaderBody.BlockNumber(),
        null => throw CborUnionWire.Uninitialized(nameof(Block))
    };

    /// <summary>
    /// Computes the Blake2b-256 hash of the block as a lowercase hex string.
    /// For post-Byron blocks, hashes the block header. For Byron blocks, hashes the raw header.
    /// </summary>
    /// <param name="self">The block instance.</param>
    /// <returns>The hex-encoded hash string.</returns>
    public static string Hash(this CBlock self) => self switch
    {
        ByronMainBlock byron => Convert.ToHexStringLower(HashByronHeader(1, byron.Header.Raw.Span)),
        ByronEbBlock ebb => Convert.ToHexStringLower(HashByronHeader(0, ebb.Header.Raw.Span)),
        AlonzoCompatibleBlock or BabbageBlock or ConwayBlock => self.Header().Hash(),
        null => throw CborUnionWire.Uninitialized(nameof(Block))
    };

    /// <summary>
    /// Gets the era from any block type.
    /// Note: <see cref="AlonzoCompatibleBlock"/> covers Shelley through Alonzo and returns <see cref="Era.Alonzo"/>.
    /// Use <see cref="Era(BlockWithEra)"/> for precise era identification.
    /// </summary>
    /// <param name="self">The block instance.</param>
    /// <returns>The era.</returns>
    public static Era Era(this CBlock self) => self switch
    {
        ByronMainBlock or ByronEbBlock => Types.Cardano.Core.Era.Byron,
        AlonzoCompatibleBlock => Types.Cardano.Core.Era.Alonzo,
        BabbageBlock => Types.Cardano.Core.Era.Babbage,
        ConwayBlock => Types.Cardano.Core.Era.Conway,
        null => throw CborUnionWire.Uninitialized(nameof(Block))
    };

    /// <summary>
    /// Gets the precise era from a <see cref="BlockWithEra"/> using its era number tag.
    /// </summary>
    /// <param name="self">The block with era instance.</param>
    /// <returns>The precise era.</returns>
    public static Era Era(this BlockWithEra self) => self.EraNumber switch
    {
        0 or 1 => Types.Cardano.Core.Era.Byron,
        2 => Types.Cardano.Core.Era.Shelley,
        3 => Types.Cardano.Core.Era.Allegra,
        4 => Types.Cardano.Core.Era.Mary,
        5 => Types.Cardano.Core.Era.Alonzo,
        6 => Types.Cardano.Core.Era.Babbage,
        7 => Types.Cardano.Core.Era.Conway,
        _ => throw new NotSupportedException($"Unknown era number: {self.EraNumber}")
    };

    /// <summary>
    /// Gets the block header from the block. Only supported for post-Byron eras.
    /// </summary>
    /// <param name="self">The block instance.</param>
    /// <returns>The block header.</returns>
    public static BlockHeader Header(this CBlock self) => self switch
    {
        AlonzoCompatibleBlock alonzoCompatibleBlock => alonzoCompatibleBlock.Header,
        BabbageBlock babbageBlock => babbageBlock.Header,
        ConwayBlock conwayBlock => conwayBlock.Header,
        ByronMainBlock or ByronEbBlock => throw new NotSupportedException(),
        null => throw CborUnionWire.Uninitialized(nameof(Block))
    };

    /// <summary>
    /// Computes the Blake2b-256 hash of the block header as a hex string.
    /// </summary>
    /// <param name="self">The block header instance.</param>
    /// <returns>The hex-encoded hash string.</returns>
    public static string Hash(this BlockHeader self)
    {
        Span<byte> hash = stackalloc byte[32];
        Blake2Fast.Blake2b.HashData(32, self.Raw.Span, hash);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>
    /// Computes the Byron block hash by wrapping the header in a CBOR tuple [tag, header_bytes] before hashing.
    /// Byron EBB uses tag=0, Byron main block uses tag=1.
    /// </summary>
    /// <param name="tag">The Byron block type tag (0 = EBB, 1 = main block).</param>
    /// <param name="headerCbor">The raw CBOR bytes of the Byron header.</param>
    /// <returns>The Blake2b-256 hash of the wrapped header.</returns>
    public static byte[] HashByronHeader(byte tag, ReadOnlySpan<byte> headerCbor)
    {
        Blake2Fast.Implementation.Blake2bHashState hasher = Blake2Fast.Blake2b.CreateIncrementalHasher(32);
        ReadOnlySpan<byte> prefix = [0x82, tag];
        hasher.Update(prefix);
        hasher.Update(headerCbor);
        return hasher.Finish();
    }

    /// <summary>The number of slots per epoch in the Byron era (fixed at 21600).</summary>
    public const ulong ByronSlotsPerEpoch = 21600;

    /// <summary>
    /// Converts a Byron main-block consensus slot id to an absolute slot:
    /// <c>epoch * <see cref="ByronSlotsPerEpoch"/> + intra-epoch slot</c>.
    /// </summary>
    public static ulong ToAbsoluteSlot(this ByronBlockCons consensus) =>
        (consensus.SlotId.Epoch * ByronSlotsPerEpoch) + consensus.SlotId.Slot;

    /// <summary>
    /// Converts a Byron epoch-boundary block (EBB) consensus to an absolute slot:
    /// <c>epoch * <see cref="ByronSlotsPerEpoch"/></c> (an EBB sits at the first slot of its epoch).
    /// </summary>
    public static ulong ToAbsoluteSlot(this ByronEbbCons consensus) => consensus.Epoch * ByronSlotsPerEpoch;

    /// <summary>
    /// Gets the transaction bodies from the block.
    /// </summary>
    /// <param name="self">The block instance.</param>
    /// <returns>The transaction bodies.</returns>
    public static IEnumerable<TransactionBody> TransactionBodies(this CBlock self) => self switch
    {
        ByronMainBlock byron => byron.Body.TxPayload
            .Select(static p => (TransactionBody)p.Transaction),
        ByronEbBlock => [],
        AlonzoCompatibleBlock alonzoCompatibleBlock => alonzoCompatibleBlock.TransactionBodies.Select(static b => (TransactionBody)b),
        BabbageBlock babbageBlock => babbageBlock.TransactionBodies.Select(static b => (TransactionBody)b),
        ConwayBlock conwayBlock => conwayBlock.TransactionBodies.Select(static b => (TransactionBody)b),
        null => throw CborUnionWire.Uninitialized(nameof(Block))
    };

    /// <summary>
    /// Gets the transaction witness sets from the block.
    /// </summary>
    /// <param name="self">The block instance.</param>
    /// <returns>The transaction witness sets.</returns>
    public static IEnumerable<TransactionWitnessSet> TransactionWitnessSets(this CBlock self) => self switch
    {
        AlonzoCompatibleBlock alonzoCompatibleBlock => alonzoCompatibleBlock.TransactionWitnessSets.Select(static b => (TransactionWitnessSet)b),
        BabbageBlock babbageBlock => babbageBlock.TransactionWitnessSets.Select(static b => (TransactionWitnessSet)b),
        ConwayBlock conwayBlock => conwayBlock.TransactionWitnessSets.Select(static b => (TransactionWitnessSet)b),
        ByronMainBlock or ByronEbBlock => [],
        null => throw CborUnionWire.Uninitialized(nameof(Block))
    };

    /// <summary>
    /// Gets the auxiliary data set mapping transaction indices to auxiliary data.
    /// </summary>
    /// <param name="self">The block instance.</param>
    /// <returns>The auxiliary data set dictionary.</returns>
    public static Dictionary<int, AuxiliaryData> AuxiliaryDataSet(this CBlock self) => self switch
    {
        AlonzoCompatibleBlock alonzoCompatibleBlock => alonzoCompatibleBlock.AuxiliaryDataSet.Value.ToDictionary(),
        BabbageBlock babbageBlock => babbageBlock.AuxiliaryDataSet.Value.ToDictionary(),
        ConwayBlock conwayBlock => conwayBlock.AuxiliaryDataSet.Value.ToDictionary(),
        ByronMainBlock or ByronEbBlock => [],
        null => throw CborUnionWire.Uninitialized(nameof(Block))
    };

    /// <summary>
    /// Gets the indices of invalid transactions in the block, if any.
    /// </summary>
    /// <param name="self">The block instance.</param>
    /// <returns>The invalid transaction indices, or null.</returns>
    public static IEnumerable<int>? InvalidTransactions(this CBlock self) => self switch
    {
        AlonzoCompatibleBlock alonzoCompatibleBlock => alonzoCompatibleBlock.InvalidTransactions,
        BabbageBlock babbageBlock => babbageBlock.InvalidTransactions,
        ConwayBlock conwayBlock => conwayBlock.InvalidTransactions,
        ByronMainBlock or ByronEbBlock => null,
        null => throw CborUnionWire.Uninitialized(nameof(Block))
    };
}
