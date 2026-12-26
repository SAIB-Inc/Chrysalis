using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Tx.Builders;

internal static class CertificateCredential
{
    // Conway/TxCert.hs: witness author, not necessarily the credential receiving a delegation.
    internal static Credential? WitnessCredential(Certificate certificate) => certificate switch
    {
        StakeRegistration or PoolRegistration or PoolRegistrationWithBlsKey or PoolRetirement => null,
        StakeDeregistration c => c.StakeCredential,
        StakeDelegation c => c.StakeCredential,
        RegCert c => c.StakeCredential,
        UnRegCert c => c.StakeCredential,
        VoteDelegCert c => c.StakeCredential,
        StakeVoteDelegCert c => c.StakeCredential,
        StakeRegDelegCert c => c.StakeCredential,
        VoteRegDelegCert c => c.StakeCredential,
        StakeVoteRegDelegCert c => c.StakeCredential,
        AuthCommitteeHotCert c => c.ColdCredential,
        ResignCommitteeColdCert c => c.ColdCredential,
        RegDrepCert c => c.DRepCredential,
        UnRegDrepCert c => c.DRepCredential,
        UpdateDrepCert c => c.DRepCredential,
        GenesisKeyDelegation or MoveInstantaneousRewardsCert => throw new NotSupportedException("Pre-Conway certificate is not supported."),
        null => throw CborUnionWire.Uninitialized(nameof(Certificate))
    };

    // The operator and the owners of a pool registration, of ten elements or of eleven with a BLS key; null for any other certificate.
    internal static (PoolId Operator, CborList<KeyHash> Owners)? Pool(Certificate certificate) => certificate switch
    {
        PoolRegistration registration => (registration.Operator, registration.PoolOwners),
        PoolRegistrationWithBlsKey registration => (registration.Operator, registration.PoolOwners),
        _ => null
    };
}
