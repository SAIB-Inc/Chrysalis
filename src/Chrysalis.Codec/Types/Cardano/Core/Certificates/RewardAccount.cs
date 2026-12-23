using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Certificates;

[CborSerializable]
public partial record RewardAccount(ReadOnlyMemory<byte> Value) : CborRecord;
