using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Byron;

[CborSerializable]
[CborList]
public readonly partial record struct ByronDlg : ICborType
{
    [CborOrder(0)] public partial ulong Epoch { get; }
    [CborOrder(1)] public partial ReadOnlyMemory<byte> Issuer { get; }
    [CborOrder(2)] public partial ReadOnlyMemory<byte> Delegate { get; }
    [CborOrder(3)] public partial ReadOnlyMemory<byte> Certificate { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct ByronBlockSig : ICborType
{
    [CborOrder(0)] public partial int Variant { get; }
    [CborOrder(1)] public partial ByronSignatureData Data { get; }
}

/// <summary>What a block signature carries: the signature alone, or a delegation certificate with the delegate's signature.</summary>
[CborSerializable]
[CborUnion]
public readonly partial union ByronSignatureData(CborBytes, ByronDelegatedSignature) : ICborType;

[CborSerializable]
[CborList]
public readonly partial record struct ByronDelegatedSignature : ICborType
{
    [CborOrder(0)] public partial ByronSignatureDelegation Delegation { get; }
    [CborOrder(1)] public partial ReadOnlyMemory<byte> Signature { get; }
}

[CborSerializable]
[CborUnion]
public readonly partial union ByronSignatureDelegation(ByronDlg, ByronLightDlg) : ICborType;

[CborSerializable]
[CborList]
public readonly partial record struct ByronLightDlg : ICborType
{
    [CborOrder(0)] public partial ByronEpochRange EpochRange { get; }
    [CborOrder(1)] public partial ReadOnlyMemory<byte> Issuer { get; }
    [CborOrder(2)] public partial ReadOnlyMemory<byte> Delegate { get; }
    [CborOrder(3)] public partial ReadOnlyMemory<byte> Certificate { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct ByronEpochRange : ICborType
{
    [CborOrder(0)] public partial ulong First { get; }
    [CborOrder(1)] public partial ulong Last { get; }
}

internal readonly record struct ByronBlockSigValidator : ICborValidator<ByronBlockSig>
{
    // blocksig = [0, signature] / [1, lwdlgsig] / [2, dlgsig]: the variant names the shape of Data.
    public bool Validate(ByronBlockSig input) => input.Data.Value switch
    {
        CborBytes => input.Variant == 0,
        ByronDelegatedSignature delegated => input.Variant == (delegated.Delegation.Value is ByronLightDlg ? 1 : 2),
        _ => false
    };
}
