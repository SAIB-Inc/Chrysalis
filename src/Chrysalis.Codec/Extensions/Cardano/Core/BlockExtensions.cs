using Blake2Fast;
using Blake2Fast.Implementation;
using CBlock = Chrysalis.Codec.Types.Cardano.Core.Block;
using CEra = Chrysalis.Codec.Types.Cardano.Core.Era;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for <see cref="CBlock"/> to access block components across eras.
/// </summary>
public static class BlockExtensions
{
    /// <summary>The number of slots per epoch in the Byron era (21600 on mainnet and preprod).</summary>
    public const ulong ByronSlotsPerEpoch = 21600;

    extension(CBlock self)
    {
        /// <summary>
        /// Gets the absolute slot number from any block era.
        /// </summary>
        /// <exception cref="OverflowException">A Byron block's absolute slot exceeds ulong.MaxValue.</exception>
        public ulong Slot => self.Views switch
        {
            ByronMainBlock byron => byron.Header.ConsensusData.ToAbsoluteSlot(),
            ByronEbBlock ebb => ebb.Header.ConsensusData.ToAbsoluteSlot(),
            AlonzoCompatibleBlock or BabbageBlock or ConwayBlock or DijkstraBlock => self.Header.HeaderBody.Slot,
            null => UnionRefusal.Default<ulong>(nameof(Block))
        };

        /// <summary>
        /// Gets the block height (block number) from any block era.
        /// Byron EBBs return 0 as they don't have block numbers.
        /// </summary>
        public ulong Height => self.Views switch
        {
            ByronMainBlock byron => byron.Header.ConsensusData.Difficulty.FirstOrDefault(),
            ByronEbBlock => 0,
            AlonzoCompatibleBlock or BabbageBlock or ConwayBlock or DijkstraBlock => self.Header.HeaderBody.BlockNumber,
            null => UnionRefusal.Default<ulong>(nameof(Block))
        };

        /// <summary>
        /// Computes the Blake2b-256 hash of the block.
        /// For post-Byron blocks, hashes the block header. For Byron blocks, hashes the raw header.
        /// Its text (<c>ToString()</c>) is lower-case hex.
        /// </summary>
        public BlockHash Hash => self.Views switch
        {
            ByronMainBlock byron => HashByronBlock(1, byron.Header.Raw.Span),
            ByronEbBlock ebb => HashByronBlock(0, ebb.Header.Raw.Span),
            AlonzoCompatibleBlock or BabbageBlock or ConwayBlock or DijkstraBlock => self.Header.Hash,
            null => UnionRefusal.Default<BlockHash>(nameof(Block))
        };

        /// <summary>
        /// Gets the era from any block type, or null for an <see cref="AlonzoCompatibleBlock"/>, which covers Shelley through Alonzo.
        /// Use the era of a <see cref="BlockWithEra"/> for precise era identification.
        /// </summary>
        public CEra? Era => self.Views switch
        {
            ByronMainBlock or ByronEbBlock => CEra.Byron,
            AlonzoCompatibleBlock => null,
            BabbageBlock => CEra.Babbage,
            ConwayBlock => CEra.Conway,
            DijkstraBlock => CEra.Dijkstra,
            null => UnionRefusal.Default<CEra?>(nameof(Block))
        };

        /// <summary>
        /// Gets the block header from the block. Only supported for post-Byron eras.
        /// </summary>
        public BlockHeader Header => self.Views switch
        {
            AlonzoCompatibleBlock alonzoCompatibleBlock => alonzoCompatibleBlock.Header,
            BabbageBlock babbageBlock => babbageBlock.Header,
            ConwayBlock conwayBlock => conwayBlock.Header,
            DijkstraBlock dijkstraBlock => dijkstraBlock.Header,
            ByronMainBlock or ByronEbBlock => throw new NotSupportedException("A Byron block has no Header."),
            null => UnionRefusal.Default<BlockHeader>(nameof(Block))
        };

        /// <summary>
        /// Gets the transaction bodies from the block, read in place.
        /// </summary>
        public TransactionBodyList TransactionBodies => self.Views switch
        {
            null => UnionRefusal.Default<TransactionBodyList>(nameof(Block)),
            _ => new TransactionBodyList(self)
        };

        /// <summary>
        /// Gets the transaction witness sets from the block, read in place.
        /// </summary>
        public TransactionWitnessSetList TransactionWitnessSets => self.Views switch
        {
            null => UnionRefusal.Default<TransactionWitnessSetList>(nameof(Block)),
            _ => new TransactionWitnessSetList(self)
        };
    }

    extension(BlockWithEra self)
    {
        /// <summary>
        /// Gets the precise era from a <see cref="BlockWithEra"/> using its era number tag.
        /// </summary>
        public CEra Era => self.EraNumber switch
        {
            0 or 1 => CEra.Byron,
            2 => CEra.Shelley,
            3 => CEra.Allegra,
            4 => CEra.Mary,
            5 => CEra.Alonzo,
            6 => CEra.Babbage,
            7 => CEra.Conway,
            8 => CEra.Dijkstra,
            _ => throw new NotSupportedException($"Unknown era number: {self.EraNumber}")
        };
    }

    extension(BlockHeader self)
    {
        /// <summary>
        /// Computes the Blake2b-256 hash of the block header, as the ledger hashes it: the header's bytes, or for a <see cref="DijkstraHeaderBody"/>
        /// the body's bytes followed by the signature's own bytes. Its text (<c>ToString()</c>) is lower-case hex.
        /// </summary>
        /// <exception cref="CborDecodeException">The header body does not start with a one-byte list head and is none of the cases of <see cref="BlockHeaderBody"/>, as in a default header.</exception>
        public BlockHash Hash
        {
            get
            {
                Span<byte> hash = stackalloc byte[32];
                ReadOnlySpan<byte> body = self._field0.Span;
                // A one-byte list head (80 to 97) holds the body's item count, so the body is not walked: 11 or 12 items (8B, 8C) is the union's Dijkstra case.
                // Any other body (indefinite, a longer head, no bytes) is read by the union.
                if (body is [>= 0x80 and <= 0x97, ..] ? body[0] is 0x8B or 0x8C : self.HeaderBody is DijkstraHeaderBody)
                {
                    Blake2bHashState hasher = Blake2b.CreateIncrementalHasher(32);
                    hasher.Update(body);
                    hasher.Update(self.BodySignature.Span);
                    hasher.Finish(hash);
                }
                else
                {
                    Blake2b.HashData(32, self.Raw.Span, hash);
                }
                return new BlockHash(hash);
            }
        }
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
        byte[] hash = new byte[32];
        HashByronHeader(tag, headerCbor, hash);
        return hash;
    }

    private static BlockHash HashByronBlock(byte tag, ReadOnlySpan<byte> headerCbor)
    {
        Span<byte> hash = stackalloc byte[32];
        HashByronHeader(tag, headerCbor, hash);
        return new BlockHash(hash);
    }

    private static void HashByronHeader(byte tag, ReadOnlySpan<byte> headerCbor, Span<byte> destination)
    {
        Blake2bHashState hasher = Blake2b.CreateIncrementalHasher(32);
        ReadOnlySpan<byte> prefix = [0x82, tag];
        hasher.Update(prefix);
        hasher.Update(headerCbor);
        hasher.Finish(destination);
    }

    /// <summary>
    /// Converts a Byron main-block consensus slot id to an absolute slot:
    /// <c>epoch * <see cref="ByronSlotsPerEpoch"/> + intra-epoch slot</c>.
    /// </summary>
    /// <exception cref="OverflowException">The absolute slot exceeds ulong.MaxValue.</exception>
    public static ulong ToAbsoluteSlot(this ByronBlockCons consensus) =>
        checked((consensus.SlotId.Epoch * ByronSlotsPerEpoch) + consensus.SlotId.Slot);

    /// <summary>
    /// Converts a Byron epoch-boundary block (EBB) consensus to an absolute slot:
    /// <c>epoch * <see cref="ByronSlotsPerEpoch"/></c> (an EBB sits at the first slot of its epoch).
    /// </summary>
    /// <exception cref="OverflowException">The absolute slot exceeds ulong.MaxValue.</exception>
    public static ulong ToAbsoluteSlot(this ByronEbbCons consensus) => checked(consensus.Epoch * ByronSlotsPerEpoch);

    /// <summary>
    /// Gets the auxiliary data set mapping transaction indices to auxiliary data.
    /// </summary>
    /// <param name="self">The block instance.</param>
    /// <returns>The auxiliary data set dictionary.</returns>
    public static Dictionary<int, AuxiliaryData> AuxiliaryDataSet(this CBlock self) => self.Views switch
    {
        AlonzoCompatibleBlock alonzoCompatibleBlock => alonzoCompatibleBlock.AuxiliaryDataSet.Value.ToDictionary(),
        BabbageBlock babbageBlock => babbageBlock.AuxiliaryDataSet.Value.ToDictionary(),
        ConwayBlock conwayBlock => conwayBlock.AuxiliaryDataSet.Value.ToDictionary(),
        DijkstraBlock dijkstraBlock => AuxiliaryDataByPosition(dijkstraBlock),
        ByronMainBlock or ByronEbBlock => [],
        null => throw CborUnionWire.Uninitialized(nameof(Block))
    };

    /// <summary>
    /// Gets the indices of invalid transactions in the block, if any.
    /// </summary>
    /// <param name="self">The block instance.</param>
    /// <returns>The invalid transaction indices, or an empty list for a Byron block. For a Dijkstra block the list is built from the transactions' flags on every read, which walks them and allocates a new list, so keep it.</returns>
    public static CborList<int>? InvalidTransactions(this CBlock self) => self.Views switch
    {
        AlonzoCompatibleBlock alonzoCompatibleBlock => alonzoCompatibleBlock.InvalidTransactions,
        BabbageBlock babbageBlock => babbageBlock.InvalidTransactions,
        ConwayBlock conwayBlock => conwayBlock.InvalidTransactions,
        DijkstraBlock dijkstraBlock => InvalidFlags(dijkstraBlock),
        ByronMainBlock or ByronEbBlock => [],
        null => throw CborUnionWire.Uninitialized(nameof(Block))
    };

    // A Dijkstra block holds the validity flag in each transaction, not as a list of the indices that failed: the list is built from the flags (empty when all are valid).
    private static CborList<int> InvalidFlags(DijkstraBlock block)
    {
        List<int> invalid = [];
        int index = 0;
        foreach (DijkstraBlockTransaction transaction in block.Body.Transactions)
        {
            if (!transaction.IsValid)
            {
                invalid.Add(index);
            }
            index++;
        }
        return CborList.Create(invalid);
    }

    // The auxiliary data sits in each transaction: the set is the positions that carry any.
    private static Dictionary<int, AuxiliaryData> AuxiliaryDataByPosition(DijkstraBlock block)
    {
        Dictionary<int, AuxiliaryData> set = [];
        int index = 0;
        foreach (DijkstraBlockTransaction transaction in block.Body.Transactions)
        {
            if (transaction.AuxiliaryData is { } data)
            {
                set[index] = data;
            }
            index++;
        }
        return set;
    }
}
