using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Plutus.Address;

/// <summary>
/// A Plutus credential: a verification key credential or a script credential.
/// </summary>
[CborSerializable]
[CborUnion]
public readonly partial union PlutusCredential(VerificationKeyCredential, ScriptCredential) : ICborType;

/// <summary>
/// A credential based on a verification key hash.
/// </summary>
[CborSerializable]
[CborConstr(0)]
[CborIndefinite]
public readonly partial record struct VerificationKeyCredential : ICborType
{
    [CborOrder(0)] public partial ReadOnlyMemory<byte> VerificationKeyHash { get; }
}

/// <summary>
/// A credential based on a script hash.
/// </summary>
[CborSerializable]
[CborConstr(1)]
[CborIndefinite]
public readonly partial record struct ScriptCredential : ICborType
{
    [CborOrder(0)] public partial ReadOnlyMemory<byte> ScriptHash { get; }
}
