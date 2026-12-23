using System.Runtime.CompilerServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Types.Cardano.Core.Transaction;

[CborSerializable]
[CborUnion(typeof(AlonzoTransactionOutput), typeof(PostAlonzoTransactionOutput), typeof(ByronTxOut))]
[Union]
public readonly partial struct TransactionOutput : ICborType
{
    /// <summary>Decodes an output and reports the number of bytes consumed.</summary>
    public static TransactionOutput Read(ReadOnlyMemory<byte> data, out int bytesConsumed)
    {
        CborReader reader = new(data.Span);
        CborDataItemType state = reader.GetCurrentDataItemType();
        if (state is CborDataItemType.Array)
        {
            return AlonzoTransactionOutput.Read(data, out bytesConsumed);
        }
        if (state is CborDataItemType.Map)
        {
            return PostAlonzoTransactionOutput.Read(data, out bytesConsumed);
        }
        throw CborError.Decode(data, 0, "Chrysalis.Codec.Types.Cardano.Core.Transaction.TransactionOutput", "registered union kind", state);
    }
}

[CborSerializable]
[CborList]
public readonly partial record struct AlonzoTransactionOutput : ICborType
{
    [CborOrder(0)] public partial AddressBytes Address { get; }
    [CborOrder(1)] public partial OutputValue Amount { get; }
    [CborOrder(2)] public partial DatumHash? DatumHash { get; }
}

[CborSerializable]
[CborMap]
public readonly partial record struct PostAlonzoTransactionOutput : ICborType
{
    [CborProperty(0)] public partial AddressBytes Address { get; }
    [CborProperty(1)] public partial OutputValue Amount { get; }
    [CborProperty(2)] public partial DatumOption? Datum { get; }
    [CborProperty(3)] public partial CborEncodedValue? ScriptRef { get; }
}
