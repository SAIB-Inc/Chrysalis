using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Codec.Types.Cardano.Core.Governance;

[CborSerializable]
public partial record MemberTermLimits(Dictionary<Credential, ulong> Value) : CborRecord;
