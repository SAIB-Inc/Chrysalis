using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Scripts;

[CborSerializable]
[CborUnion]
public readonly partial union NativeScript(ScriptPubKey, ScriptAll, ScriptAny, ScriptNOfK, InvalidBefore, InvalidHereafter) : ICborType;

[CborSerializable]
[CborList]
[CborIndex(0)]
public readonly partial record struct ScriptPubKey : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial ReadOnlyMemory<byte> KeyHash { get; }
}

[CborSerializable]
[CborList]
[CborIndex(1)]
public readonly partial record struct ScriptAll : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial CborList<NativeScript> Scripts { get; }
}

[CborSerializable]
[CborList]
[CborIndex(2)]
public readonly partial record struct ScriptAny : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial CborList<NativeScript> Scripts { get; }
}

[CborSerializable]
[CborList]
[CborIndex(3)]
public readonly partial record struct ScriptNOfK : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial int N { get; }
    [CborOrder(2)] public partial CborList<NativeScript> Scripts { get; }
}

[CborSerializable]
[CborList]
[CborIndex(4)]
public readonly partial record struct InvalidBefore : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial ulong Slot { get; }
}

[CborSerializable]
[CborList]
[CborIndex(5)]
public readonly partial record struct InvalidHereafter : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial ulong Slot { get; }
}
