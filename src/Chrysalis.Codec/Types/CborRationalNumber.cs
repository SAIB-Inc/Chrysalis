using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types;

[CborSerializable]
[CborTag(30)]
[CborList]
[CborDefinite]
public partial record CborRationalNumber(
    [CborOrder(0)] ulong Numerator,
    [CborOrder(1)] ulong Denominator
) : ICborType
{
    public ReadOnlyMemory<byte> Raw { get; set; }
    public ulong ConstrIndex => 0;
    public bool IsIndefinite { get; set; }
}
