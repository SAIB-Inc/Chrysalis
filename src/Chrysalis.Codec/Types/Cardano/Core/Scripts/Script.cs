using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Scripts;

[CborSerializable]
[CborUnion]
public readonly partial union Script(MultiSigScript, PlutusV1Script, PlutusV2Script, PlutusV3Script, PlutusV4Script) : ICborType;

[CborSerializable]
[CborList]
[CborIndex(0)]
public readonly partial record struct MultiSigScript : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial NativeScript NativeScript { get; }
}

[CborSerializable]
[CborList]
[CborIndex(1)]
public readonly partial record struct PlutusV1Script : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial ReadOnlyMemory<byte> ScriptBytes { get; }
}

[CborSerializable]
[CborList]
[CborIndex(2)]
public readonly partial record struct PlutusV2Script : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial ReadOnlyMemory<byte> ScriptBytes { get; }
}

[CborSerializable]
[CborList]
[CborIndex(3)]
public readonly partial record struct PlutusV3Script : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial ReadOnlyMemory<byte> ScriptBytes { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: a Plutus V4 script, `[4, bytes]` (the ledger's golden transaction carries it).</summary>
[CborSerializable]
[CborList]
[CborIndex(4)]
public readonly partial record struct PlutusV4Script : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial ReadOnlyMemory<byte> ScriptBytes { get; }
}
