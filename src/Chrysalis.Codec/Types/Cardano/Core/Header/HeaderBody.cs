using System.Runtime.CompilerServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Header;

[CborSerializable]
[CborUnion(typeof(AlonzoHeaderBody), typeof(BabbageHeaderBody), typeof(DijkstraHeaderBody))]
[Union]
public readonly partial struct BlockHeaderBody : ICborType;

[CborSerializable]
[CborList]
public readonly partial record struct AlonzoHeaderBody : ICborType
{
    [CborOrder(0)] public partial ulong BlockNumber { get; }
    [CborOrder(1)] public partial ulong Slot { get; }
    [CborOrder(2), CborNullable] public partial BlockHash? PrevHash { get; }
    [CborOrder(3)] public partial ReadOnlyMemory<byte> IssuerVkey { get; }
    [CborOrder(4)] public partial ReadOnlyMemory<byte> VrfVkey { get; }
    [CborOrder(5)] public partial VrfCert NonceVrf { get; }
    [CborOrder(6)] public partial VrfCert LeaderVrf { get; }
    [CborOrder(7)] public partial ulong BodySize { get; }
    [CborOrder(8)] public partial Hash32 BodyHash { get; }
    [CborOrder(9)] public partial ReadOnlyMemory<byte> OperationalCertHotVkey { get; }
    [CborOrder(10)] public partial ulong OperationalCertSequenceNumber { get; }
    [CborOrder(11)] public partial ulong OperationalCertKesPeriod { get; }
    [CborOrder(12)] public partial ReadOnlyMemory<byte> OperationalCertSigma { get; }
    [CborOrder(13)] public partial ulong ProtocolMajor { get; }
    [CborOrder(14)] public partial ulong ProtocolMinor { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct BabbageHeaderBody : ICborType
{
    [CborOrder(0)] public partial ulong BlockNumber { get; }
    [CborOrder(1)] public partial ulong Slot { get; }
    [CborOrder(2), CborNullable] public partial BlockHash? PrevHash { get; }
    [CborOrder(3)] public partial ReadOnlyMemory<byte> IssuerVkey { get; }
    [CborOrder(4)] public partial ReadOnlyMemory<byte> VrfVkey { get; }
    [CborOrder(5)] public partial VrfCert VrfResult { get; }
    [CborOrder(6)] public partial ulong BodySize { get; }
    [CborOrder(7)] public partial Hash32 BodyHash { get; }
    [CborOrder(8)] public partial OperationalCert OperationalCert { get; }
    [CborOrder(9)] public partial ProtocolVersion ProtocolVersion { get; }
}

/// <summary>The Dijkstra header body that node 12.0.0 writes: Babbage's ten fields, then whether the block body holds a Leios certificate and the endorser block announcement or nil.</summary>
[CborSerializable]
[CborList]
public readonly partial record struct DijkstraHeaderBody : ICborType
{
    [CborOrder(0)] public partial ulong BlockNumber { get; }
    [CborOrder(1)] public partial ulong Slot { get; }
    [CborOrder(2), CborNullable] public partial BlockHash? PrevHash { get; }
    [CborOrder(3)] public partial ReadOnlyMemory<byte> IssuerVkey { get; }
    [CborOrder(4)] public partial ReadOnlyMemory<byte> VrfVkey { get; }
    [CborOrder(5)] public partial VrfCert VrfResult { get; }
    [CborOrder(6)] public partial ulong BodySize { get; }
    [CborOrder(7)] public partial Hash32 BodyHash { get; }
    [CborOrder(8)] public partial OperationalCert OperationalCert { get; }
    [CborOrder(9)] public partial ProtocolVersion ProtocolVersion { get; }
    [CborOrder(10)] public partial bool BodyContainsLeiosCertificate { get; }
    [CborOrder(11), CborNullable] public partial EndorserBlockAnnouncement? EndorserBlockAnnouncement { get; }
}

/// <summary>An endorser block announcement in a Dijkstra header: the hash of the announced endorser block's references and their size in bytes.</summary>
[CborSerializable]
[CborList]
public readonly partial record struct EndorserBlockAnnouncement : ICborType
{
    [CborOrder(0)] public partial Hash32 Hash { get; }
    [CborOrder(1)] public partial ulong Size { get; }
}
