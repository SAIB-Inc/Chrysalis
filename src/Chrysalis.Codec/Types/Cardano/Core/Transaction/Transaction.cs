using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

namespace Chrysalis.Codec.Types.Cardano.Core.Transaction;

[CborSerializable]
[CborUnion]
public readonly partial union Transaction(PostMaryTransaction, AllegraTransaction, ShelleyTransaction, DijkstraTransaction, DijkstraLegacyTransaction) : ICborType
{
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
