using System.Runtime.CompilerServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Types.Cardano.Core.Transaction;

[CborSerializable]
[CborUnion(typeof(PostMaryTransaction), typeof(AllegraTransaction), typeof(ShelleyTransaction), typeof(DijkstraTransaction), typeof(DijkstraLegacyTransaction))]
[Union]
public readonly partial struct Transaction : ICborType
{
    /// <summary>Gets the transaction body, read lazily from the era the transaction was read under.</summary>
    public TransactionBody Body => TransactionEraReader.ReadBody(Item(0), SelectedEra, out _);

    /// <summary>Gets the witness set, read lazily from the era the transaction was read under.</summary>
    public TransactionWitnessSet Witnesses => TransactionEraReader.ReadWitnesses(Item(1), SelectedEra, out _);

    /// <summary>Gets the auxiliary data, or null; a Shelley transaction's metadata comes as the Metadata case.</summary>
    public AuxiliaryData? AuxiliaryData
    {
        get
        {
            if (TryGetValue(out PostMaryTransaction postMary)) { return postMary.AuxiliaryData; }
            if (TryGetValue(out AllegraTransaction allegra)) { return allegra.AuxiliaryData; }
            if (TryGetValue(out ShelleyTransaction shelley)) { return shelley.Metadata is { } metadata ? (AuxiliaryData)metadata : null; }
            if (TryGetValue(out DijkstraTransaction dijkstra)) { return dijkstra.AuxiliaryData; }
            return TryGetValue(out DijkstraLegacyTransaction legacy) ? legacy.AuxiliaryData : throw CborUnionWire.Uninitialized(nameof(Transaction));
        }
    }

    /// <summary>Gets the size of the transaction in bytes.</summary>
    public int Size => HasValue ? Raw.Length : throw CborUnionWire.Uninitialized(nameof(Transaction));

    /// <summary>Gets the transaction id. Hashes the body (Blake2b-256) on every read; allocates nothing; store it if you need it twice.</summary>
    public TxId Id => Body.Hash;

    /// <summary>Gets the transaction as CBOR bytes.</summary>
    public byte[] ToCbor() => CborSerializer.Serialize(this);

    /// <summary>Gets the transaction as lower-case CBOR hex.</summary>
    public string ToCborHex() => Convert.ToHexStringLower(ToCbor());

    private ReadOnlyMemory<byte> Item(int index) => HasValue ? CborViewWalk.ListItem(Raw, index) : throw CborUnionWire.Uninitialized(nameof(Transaction));

    /// <summary>Decodes a stand-alone transaction from the specified era.</summary>
    public static Transaction Read(ReadOnlyMemory<byte> data, Era era) => Read(data, era, out _);

    /// <summary>Decodes a stand-alone transaction and reports the number of bytes consumed.</summary>
    public static Transaction Read(ReadOnlyMemory<byte> data, Era era, out int bytesConsumed)
    {
        try
        {
            int maxDepth = CborSerializer.MaxDepth;
            if (maxDepth != 0)
            {
                CborSerializer.CheckDepth(data, maxDepth, nameof(Transaction));
            }

            return TransactionEraReader.Read(data, era, out bytesConsumed);
        }
        catch (Exception error) when (error is not CborDecodeException && CborError.IsDecodeFailure(error))
        {
            throw CborError.Wrap(error, data, nameof(Transaction), "transaction envelope");
        }
    }
}

[CborSerializable]
[CborList]
[CborDefinite(4)]
public readonly partial record struct PostMaryTransaction : ICborType
{
    [CborOrder(0)] public partial TransactionBody Body { get; }
    [CborOrder(1)] public partial TransactionWitnessSet Witnesses { get; }
    [CborOrder(2)] public partial bool IsValid { get; }
    [CborOrder(3)] public partial AuxiliaryData? AuxiliaryData { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct AllegraTransaction : ICborType
{
    [CborOrder(0)] public partial TransactionBody Body { get; }
    [CborOrder(1)] public partial TransactionWitnessSet Witnesses { get; }
    [CborOrder(2), CborNullable] public partial AuxiliaryData? AuxiliaryData { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct ShelleyTransaction : ICborType
{
    [CborOrder(0)] public partial TransactionBody Body { get; }
    [CborOrder(1)] public partial TransactionWitnessSet Witnesses { get; }
    [CborOrder(2), CborNullable] public partial Metadata? Metadata { get; }
}
