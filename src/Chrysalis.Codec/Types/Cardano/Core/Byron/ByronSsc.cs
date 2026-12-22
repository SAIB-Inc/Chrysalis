using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Byron;

[CborSerializable]
[CborUnion]
public readonly partial union ByronSscProof(ByronSscCommitmentsProof, ByronSscOpeningsProof, ByronSscSharesProof, ByronSscCertificatesProof) : ICborType;

[CborSerializable]
[CborList]
[CborIndex(0)]
public readonly partial record struct ByronSscCommitmentsProof : ICborType
{
    [CborOrder(0)] public partial int Variant { get; }
    [CborOrder(1)] public partial Hash32 CommitmentsHash { get; }
    [CborOrder(2)] public partial Hash32 CertificatesHash { get; }
}

[CborSerializable]
[CborList]
[CborIndex(1)]
public readonly partial record struct ByronSscOpeningsProof : ICborType
{
    [CborOrder(0)] public partial int Variant { get; }
    [CborOrder(1)] public partial Hash32 OpeningsHash { get; }
    [CborOrder(2)] public partial Hash32 CertificatesHash { get; }
}

[CborSerializable]
[CborList]
[CborIndex(2)]
public readonly partial record struct ByronSscSharesProof : ICborType
{
    [CborOrder(0)] public partial int Variant { get; }
    [CborOrder(1)] public partial Hash32 SharesHash { get; }
    [CborOrder(2)] public partial Hash32 CertificatesHash { get; }
}

[CborSerializable]
[CborList]
[CborIndex(3)]
public readonly partial record struct ByronSscCertificatesProof : ICborType
{
    [CborOrder(0)] public partial int Variant { get; }
    [CborOrder(1)] public partial Hash32 CertificatesHash { get; }
}

[CborSerializable]
[CborUnion]
public readonly partial union ByronSscPayload(ByronSscCommitmentsPayload, ByronSscOpeningsPayload, ByronSscSharesPayload, ByronSscCertificatesPayload) : ICborType;

[CborSerializable]
[CborList]
[CborIndex(0)]
public readonly partial record struct ByronSscCommitmentsPayload : ICborType
{
    [CborOrder(0)] public partial int Variant { get; }
    [CborOrder(1)] public partial CborList<ByronSscSignedCommitment> Commitments { get; }
    [CborOrder(2)] public partial CborList<ByronSscCertificate> Certificates { get; }
}

[CborSerializable]
[CborList]
[CborIndex(1)]
public readonly partial record struct ByronSscOpeningsPayload : ICborType
{
    [CborOrder(0)] public partial int Variant { get; }
    [CborOrder(1)] public partial CborMap<Hash28, ReadOnlyMemory<byte>> Openings { get; }
    [CborOrder(2)] public partial CborList<ByronSscCertificate> Certificates { get; }
}

[CborSerializable]
[CborList]
[CborIndex(2)]
public readonly partial record struct ByronSscSharesPayload : ICborType
{
    [CborOrder(0)] public partial int Variant { get; }
    [CborOrder(1)] public partial CborMap<Hash28, ByronShareMap> Shares { get; }
    [CborOrder(2)] public partial CborList<ByronSscCertificate> Certificates { get; }
}

[CborSerializable]
[CborList]
[CborIndex(3)]
public readonly partial record struct ByronSscCertificatesPayload : ICborType
{
    [CborOrder(0)] public partial int Variant { get; }
    [CborOrder(1)] public partial CborList<ByronSscCertificate> Certificates { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct ByronSscSignedCommitment : ICborType
{
    [CborOrder(0)] public partial ReadOnlyMemory<byte> PublicKey { get; }
    [CborOrder(1)] public partial ByronSscCommitment Commitment { get; }
    [CborOrder(2)] public partial ReadOnlyMemory<byte> Signature { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct ByronSscCommitment : ICborType
{
    [CborOrder(0)] public partial CborMap<ReadOnlyMemory<byte>, CborList<ReadOnlyMemory<byte>>> Shares { get; }
    [CborOrder(1)] public partial ByronSscSecretProof Proof { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct ByronSscSecretProof : ICborType
{
    [CborOrder(0)] public partial ReadOnlyMemory<byte> ExtraGen { get; }
    [CborOrder(1)] public partial ReadOnlyMemory<byte> Proof { get; }
    [CborOrder(2)] public partial ReadOnlyMemory<byte> ParallelProofs { get; }
    [CborOrder(3)] public partial CborList<ReadOnlyMemory<byte>> Commitments { get; }
}

/// <summary>A VSS certificate in the order the node reads it, <c>[vssKey, expiryEpoch, signature, signingKey]</c>; the schema text lists another order.</summary>
[CborSerializable]
[CborList]
public readonly partial record struct ByronSscCertificate : ICborType
{
    [CborOrder(0)] public partial ReadOnlyMemory<byte> VssKey { get; }
    [CborOrder(1)] public partial ulong ExpiryEpoch { get; }
    [CborOrder(2)] public partial ReadOnlyMemory<byte> Signature { get; }
    [CborOrder(3)] public partial ReadOnlyMemory<byte> SigningKey { get; }
}

/// <summary>The decrypted shares one stakeholder holds, in the map form the node reads; the pair form of the schema text is not read.</summary>
[CborSerializable]
public readonly partial record struct ByronShareMap : ICborType
{
    public partial CborMap<Hash28, CborList<ReadOnlyMemory<byte>>> Value { get; }
}
