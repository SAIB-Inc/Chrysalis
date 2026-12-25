using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.Governance;

namespace Chrysalis.Codec.Types.Cardano.Core.Certificates;

[CborSerializable]
[CborUnion]
public readonly partial union Certificate(StakeRegistration, StakeDeregistration, StakeDelegation, PoolRegistration, PoolRegistrationWithBlsKey, PoolRetirement, GenesisKeyDelegation, MoveInstantaneousRewardsCert, RegCert, UnRegCert, VoteDelegCert, StakeVoteDelegCert, StakeRegDelegCert, VoteRegDelegCert, StakeVoteRegDelegCert, AuthCommitteeHotCert, ResignCommitteeColdCert, RegDrepCert, UnRegDrepCert, UpdateDrepCert) : ICborType;

[CborSerializable]
[CborList]
[CborIndex(0)]
public readonly partial record struct StakeRegistration : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential StakeCredential { get; }
}

[CborSerializable]
[CborList]
[CborIndex(1)]
public readonly partial record struct StakeDeregistration : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential StakeCredential { get; }
}

[CborSerializable]
[CborList]
[CborIndex(2)]
public readonly partial record struct StakeDelegation : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential StakeCredential { get; }
    [CborOrder(2)] public partial PoolId PoolKeyHash { get; }
}

[CborSerializable]
[CborList]
[CborIndex(3)]
public readonly partial record struct PoolRegistration : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial PoolId Operator { get; }
    [CborOrder(2)] public partial Hash32 VrfKeyHash { get; }
    [CborOrder(3)] public partial ulong Pledge { get; }
    [CborOrder(4)] public partial ulong Cost { get; }
    [CborOrder(5)] public partial CborRationalNumber Margin { get; }
    [CborOrder(6)] public partial RewardAccount RewardAccount { get; }
    [CborOrder(7)] public partial CborList<KeyHash> PoolOwners { get; }
    [CborOrder(8)] public partial CborList<Relay> Relays { get; }
    [CborOrder(9), CborNullable] public partial PoolMetadata? PoolMetadata { get; }
}

[CborSerializable]
[CborList]
[CborIndex(4)]
public readonly partial record struct PoolRetirement : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial PoolId PoolKeyHash { get; }
    [CborOrder(2)] public partial ulong Epoch { get; }
}

[CborSerializable]
[CborList]
[CborIndex(5)]
public readonly partial record struct GenesisKeyDelegation : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Hash28 GenesisHash { get; }
    [CborOrder(2)] public partial Hash28 GenesisDelegateHash { get; }
    [CborOrder(3)] public partial Hash32 VrfKeyHash { get; }
}

[CborSerializable]
[CborList]
[CborIndex(6)]
public readonly partial record struct MoveInstantaneousRewardsCert : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial MoveInstantaneousReward MoveInstantaneousReward { get; }
}

[CborSerializable]
[CborList]
[CborIndex(7)]
public readonly partial record struct RegCert : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential StakeCredential { get; }
    [CborOrder(2)] public partial ulong Coin { get; }
}

[CborSerializable]
[CborList]
[CborIndex(8)]
public readonly partial record struct UnRegCert : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential StakeCredential { get; }
    [CborOrder(2)] public partial ulong Coin { get; }
}

[CborSerializable]
[CborList]
[CborIndex(9)]
public readonly partial record struct VoteDelegCert : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential StakeCredential { get; }
    [CborOrder(2)] public partial DRep DRep { get; }
}

[CborSerializable]
[CborList]
[CborIndex(10)]
public readonly partial record struct StakeVoteDelegCert : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential StakeCredential { get; }
    [CborOrder(2)] public partial PoolId PoolKeyHash { get; }
    [CborOrder(3)] public partial DRep DRep { get; }
}

[CborSerializable]
[CborList]
[CborIndex(11)]
public readonly partial record struct StakeRegDelegCert : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential StakeCredential { get; }
    [CborOrder(2)] public partial PoolId PoolKeyHash { get; }
    [CborOrder(3)] public partial ulong Coin { get; }
}

[CborSerializable]
[CborList]
[CborIndex(12)]
public readonly partial record struct VoteRegDelegCert : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential StakeCredential { get; }
    [CborOrder(2)] public partial DRep DRep { get; }
    [CborOrder(3)] public partial ulong Coin { get; }
}

[CborSerializable]
[CborList]
[CborIndex(13)]
public readonly partial record struct StakeVoteRegDelegCert : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential StakeCredential { get; }
    [CborOrder(2)] public partial PoolId PoolKeyHash { get; }
    [CborOrder(3)] public partial DRep DRep { get; }
    [CborOrder(4)] public partial ulong Coin { get; }
}

[CborSerializable]
[CborList]
[CborIndex(14)]
public readonly partial record struct AuthCommitteeHotCert : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential ColdCredential { get; }
    [CborOrder(2)] public partial Credential HotCredential { get; }
}

[CborSerializable]
[CborList]
[CborIndex(15)]
public readonly partial record struct ResignCommitteeColdCert : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential ColdCredential { get; }
    [CborOrder(2), CborNullable] public partial Anchor? Anchor { get; }
}

[CborSerializable]
[CborList]
[CborIndex(16)]
public readonly partial record struct RegDrepCert : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential DRepCredential { get; }
    [CborOrder(2)] public partial ulong Coin { get; }
    [CborOrder(3), CborNullable] public partial Anchor? Anchor { get; }
}

[CborSerializable]
[CborList]
[CborIndex(17)]
public readonly partial record struct UnRegDrepCert : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential DRepCredential { get; }
    [CborOrder(2)] public partial ulong Coin { get; }
}

[CborSerializable]
[CborList]
[CborIndex(18)]
public readonly partial record struct UpdateDrepCert : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial Credential DRepCredential { get; }
    [CborOrder(2), CborNullable] public partial Anchor? Anchor { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: a pool registration of eleven elements, the BLS key after the VRF key; one without the key keeps the ten-element `PoolRegistration`.</summary>
[CborSerializable]
[CborList]
[CborIndex(3)]
public readonly partial record struct PoolRegistrationWithBlsKey : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial PoolId Operator { get; }
    [CborOrder(2)] public partial Hash32 VrfKeyHash { get; }
    [CborOrder(3), CborNullable] public partial BlsKey? BlsKey { get; }
    [CborOrder(4)] public partial ulong Pledge { get; }
    [CborOrder(5)] public partial ulong Cost { get; }
    [CborOrder(6)] public partial CborRationalNumber Margin { get; }
    [CborOrder(7)] public partial RewardAccount RewardAccount { get; }
    [CborOrder(8)] public partial CborList<KeyHash> PoolOwners { get; }
    [CborOrder(9)] public partial CborList<Relay> Relays { get; }
    [CborOrder(10), CborNullable] public partial PoolMetadata? PoolMetadata { get; }
}

/// <summary>Experimental, its form can change until mainnet enters the Dijkstra era: a BLS public key and its proof of possession.</summary>
[CborSerializable]
[CborList]
public readonly partial record struct BlsKey : ICborType
{
    [CborOrder(0)] public partial ReadOnlyMemory<byte> PublicKey { get; }
    [CborOrder(1)] public partial ReadOnlyMemory<byte> PossessionProof { get; }
}
