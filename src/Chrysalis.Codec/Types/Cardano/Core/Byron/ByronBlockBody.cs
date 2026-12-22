using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Byron;

[CborSerializable]
[CborList]
public readonly partial record struct ByronBlockBody : ICborType
{
    [CborOrder(0)] public partial CborList<ByronTxPayload> TxPayload { get; }
    [CborOrder(1)] public partial ByronSscPayload SscPayload { get; }
    [CborOrder(2)] public partial CborList<ByronDlg> DlgPayload { get; }
    [CborOrder(3)] public partial ByronUpdatePayload UpdPayload { get; }
}
