using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Common;

[CborSerializable]
public partial record CborBoundedBytes(ReadOnlyMemory<byte> Value) : ICborType
{
    public ReadOnlyMemory<byte> Raw { get; set; }
    public ulong ConstrIndex => 0;
    public bool IsIndefinite { get; set; }
}
