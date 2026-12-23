using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Common;

namespace Chrysalis.Codec.Types.Cardano.Core.Byron;

[CborSerializable]
[CborList]
public readonly partial record struct ByronUpdatePayload : ICborType
{
    /// <summary>No proposal or one.</summary>
    [CborOrder(0)] public partial CborList<ByronUpdateProposal> Proposal { get; }
    [CborOrder(1)] public partial CborList<ByronUpdateVote> Votes { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct ByronUpdateProposal : ICborType
{
    [CborOrder(0)] public partial ByronBlockVersion BlockVersion { get; }
    [CborOrder(1)] public partial ByronBlockVersionModifier BlockVersionModifier { get; }
    [CborOrder(2)] public partial ByronSoftwareVersion SoftwareVersion { get; }
    [CborOrder(3)] public partial CborMap<string, ByronUpdateData> Data { get; }
    [CborOrder(4)] public partial ByronAttributes Attributes { get; }
    [CborOrder(5)] public partial ReadOnlyMemory<byte> Issuer { get; }
    [CborOrder(6)] public partial ReadOnlyMemory<byte> Signature { get; }
}

/// <summary>The protocol parameters a proposal changes. Each member is a list of no item (unchanged) or one (the new value). The node reads the five <see cref="PlutusBigInt"/> members as numbers of any size.</summary>
[CborSerializable]
[CborList]
public readonly partial record struct ByronBlockVersionModifier : ICborType
{
    [CborOrder(0)] public partial CborList<ulong> ScriptVersion { get; }
    [CborOrder(1)] public partial CborList<PlutusBigInt> SlotDuration { get; }
    [CborOrder(2)] public partial CborList<PlutusBigInt> MaxBlockSize { get; }
    [CborOrder(3)] public partial CborList<PlutusBigInt> MaxHeaderSize { get; }
    [CborOrder(4)] public partial CborList<PlutusBigInt> MaxTxSize { get; }
    [CborOrder(5)] public partial CborList<PlutusBigInt> MaxProposalSize { get; }
    [CborOrder(6)] public partial CborList<ulong> MpcThreshold { get; }
    [CborOrder(7)] public partial CborList<ulong> HeavyDelegationThreshold { get; }
    [CborOrder(8)] public partial CborList<ulong> UpdateVoteThreshold { get; }
    [CborOrder(9)] public partial CborList<ulong> UpdateProposalThreshold { get; }
    [CborOrder(10)] public partial CborList<ulong> UpdateImplicit { get; }
    [CborOrder(11)] public partial CborList<ByronSoftForkRule> SoftForkRule { get; }
    [CborOrder(12)] public partial CborList<ByronTxFeePolicy> TxFeePolicy { get; }
    [CborOrder(13)] public partial CborList<ulong> UnlockStakeEpoch { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct ByronSoftForkRule : ICborType
{
    [CborOrder(0)] public partial ulong InitThreshold { get; }
    [CborOrder(1)] public partial ulong MinThreshold { get; }
    [CborOrder(2)] public partial ulong ThresholdDecrement { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct ByronTxFeePolicy : ICborType
{
    [CborOrder(0)] public partial int Variant { get; }
    [CborOrder(1)] public partial CborEncodedValue Data { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct ByronUpdateData : ICborType
{
    [CborOrder(0)] public partial Hash32 AppDiffHash { get; }
    [CborOrder(1)] public partial Hash32 PackageHash { get; }
    [CborOrder(2)] public partial Hash32 UpdaterHash { get; }
    [CborOrder(3)] public partial Hash32 MetadataHash { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct ByronUpdateVote : ICborType
{
    [CborOrder(0)] public partial ReadOnlyMemory<byte> Voter { get; }
    [CborOrder(1)] public partial Hash32 ProposalId { get; }
    [CborOrder(2)] public partial bool Decision { get; }
    [CborOrder(3)] public partial ReadOnlyMemory<byte> Signature { get; }
}
