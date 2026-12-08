using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using CCertificate = Chrysalis.Codec.Types.Cardano.Core.Certificates.Certificate;

namespace Chrysalis.Codec.Extensions.Cardano.Core.Certificates;

/// <summary>
/// Extension methods for <see cref="CCertificate"/> to access certificate properties across types.
/// </summary>
public static class CertificateExtensions
{
    /// <summary>
    /// Gets the certificate type tag.
    /// </summary>
    /// <param name="self">The certificate instance.</param>
    /// <returns>The type tag value.</returns>
    public static int Tag(this CCertificate self) => self switch
    {
        StakeRegistration stakeRegistration => stakeRegistration.Tag,
        StakeDeregistration stakeDeregistration => stakeDeregistration.Tag,
        StakeDelegation stakeDelegation => stakeDelegation.Tag,
        PoolRegistration poolRegistration => poolRegistration.Tag,
        PoolRegistrationWithBlsKey poolRegistrationWithBlsKey => poolRegistrationWithBlsKey.Tag,
        PoolRetirement poolRetirement => poolRetirement.Tag,
        GenesisKeyDelegation genesisKeyDelegation => genesisKeyDelegation.Tag,
        MoveInstantaneousRewardsCert moveInstantaneousRewards => moveInstantaneousRewards.Tag,
        RegCert regCert => regCert.Tag,
        UnRegCert unRegCert => unRegCert.Tag,
        VoteDelegCert voteDelegCert => voteDelegCert.Tag,
        StakeVoteDelegCert stakeVoteDelegCert => stakeVoteDelegCert.Tag,
        StakeRegDelegCert stakeRegDelegCert => stakeRegDelegCert.Tag,
        VoteRegDelegCert voteRegDelegCert => voteRegDelegCert.Tag,
        StakeVoteRegDelegCert stakeVoteRegDelegCert => stakeVoteRegDelegCert.Tag,
        AuthCommitteeHotCert authCommitteeHotCert => authCommitteeHotCert.Tag,
        ResignCommitteeColdCert resignCommitteeColdCert => resignCommitteeColdCert.Tag,
        RegDrepCert regDrepCert => regDrepCert.Tag,
        UnRegDrepCert unRegDrepCert => unRegDrepCert.Tag,
        UpdateDrepCert updateDrepCert => updateDrepCert.Tag,
        null => throw CborUnionWire.Uninitialized(nameof(Certificate))
    };

    /// <summary>
    /// Gets the stake credential from the certificate, if applicable.
    /// </summary>
    /// <param name="self">The certificate instance.</param>
    /// <returns>The stake credential, or null.</returns>
    public static Credential? StakeCredential(this CCertificate self) => self switch
    {
        StakeRegistration stakeRegistration => stakeRegistration.StakeCredential,
        StakeDeregistration stakeDeregistration => stakeDeregistration.StakeCredential,
        StakeDelegation stakeDelegation => stakeDelegation.StakeCredential,
        RegCert regCert => regCert.StakeCredential,
        UnRegCert unRegCert => unRegCert.StakeCredential,
        VoteDelegCert voteDelegCert => voteDelegCert.StakeCredential,
        StakeVoteDelegCert stakeVoteDelegCert => stakeVoteDelegCert.StakeCredential,
        StakeRegDelegCert stakeRegDelegCert => stakeRegDelegCert.StakeCredential,
        VoteRegDelegCert voteRegDelegCert => voteRegDelegCert.StakeCredential,
        StakeVoteRegDelegCert stakeVoteRegDelegCert => stakeVoteRegDelegCert.StakeCredential,
        _ => null
    };

    /// <summary>
    /// Gets the DRep credential from the certificate, if applicable.
    /// </summary>
    /// <param name="self">The certificate instance.</param>
    /// <returns>The DRep credential, or null.</returns>
    public static Credential? DRepCredential(this CCertificate self) => self switch
    {
        RegDrepCert regDrepCert => regDrepCert.DRepCredential,
        UnRegDrepCert unRegDrepCert => unRegDrepCert.DRepCredential,
        UpdateDrepCert updateDrepCert => updateDrepCert.DRepCredential,
        _ => null
    };

    /// <summary>
    /// Gets the pool key hash from the certificate, if applicable.
    /// </summary>
    /// <param name="self">The certificate instance.</param>
    /// <returns>The pool key hash bytes, or null.</returns>
    public static PoolId? PoolKeyHash(this CCertificate self) => self switch
    {
        StakeDelegation stakeDelegation => (PoolId?)stakeDelegation.PoolKeyHash,
        PoolRetirement poolRetirement => poolRetirement.PoolKeyHash,
        StakeVoteDelegCert stakeVoteDelegCert => stakeVoteDelegCert.PoolKeyHash,
        StakeRegDelegCert stakeRegDelegCert => stakeRegDelegCert.PoolKeyHash,
        StakeVoteRegDelegCert stakeVoteRegDelegCert => stakeVoteRegDelegCert.PoolKeyHash,
        _ => null
    };

    /// <summary>
    /// Gets the coin deposit amount from the certificate, if applicable.
    /// </summary>
    /// <param name="self">The certificate instance.</param>
    /// <returns>The coin amount, or null.</returns>
    public static ulong? Coin(this CCertificate self) => self switch
    {
        RegCert regCert => regCert.Coin,
        UnRegCert unRegCert => unRegCert.Coin,
        StakeRegDelegCert stakeRegDelegCert => stakeRegDelegCert.Coin,
        VoteRegDelegCert voteRegDelegCert => voteRegDelegCert.Coin,
        StakeVoteRegDelegCert stakeVoteRegDelegCert => stakeVoteRegDelegCert.Coin,
        RegDrepCert regDrepCert => regDrepCert.Coin,
        UnRegDrepCert unRegDrepCert => unRegDrepCert.Coin,
        _ => null
    };

    /// <summary>
    /// Returns the deposit amount this certificate requires, or 0.
    /// Conway certs (RegCert, etc.) carry the deposit in the certificate itself.
    /// Legacy certs (StakeRegistration, PoolRegistration) use protocol parameters.
    /// </summary>
    public static ulong GetDeposit(this CCertificate self, ulong keyDeposit, ulong poolDeposit) => self switch
    {
        StakeRegistration => keyDeposit,
        PoolRegistration or PoolRegistrationWithBlsKey => poolDeposit,
        RegCert r => r.Coin,
        StakeRegDelegCert r => r.Coin,
        VoteRegDelegCert r => r.Coin,
        StakeVoteRegDelegCert r => r.Coin,
        RegDrepCert r => r.Coin,
        _ => 0
    };

    /// <summary>
    /// Returns the refund amount this certificate returns, or 0.
    /// Deregistration certificates refund the original deposit.
    /// </summary>
    public static ulong GetRefund(this CCertificate self, ulong keyDeposit, ulong poolDeposit)
    {
        _ = poolDeposit; // Retained for source compatibility; retirement does not refund coin here.
        return self switch
        {
            StakeDeregistration => keyDeposit,
            UnRegCert r => r.Coin,
            UnRegDrepCert r => r.Coin,
            _ => 0
        };
    }

    /// <summary>
    /// Gets the DRep from the certificate, if applicable.
    /// </summary>
    /// <param name="self">The certificate instance.</param>
    /// <returns>The DRep, or null.</returns>
    public static DRep? DRep(this CCertificate self) => self switch
    {
        VoteDelegCert voteDelegCert => voteDelegCert.DRep,
        StakeVoteDelegCert stakeVoteDelegCert => stakeVoteDelegCert.DRep,
        VoteRegDelegCert voteRegDelegCert => voteRegDelegCert.DRep,
        StakeVoteRegDelegCert stakeVoteRegDelegCert => stakeVoteRegDelegCert.DRep,
        _ => null
    };

    /// <summary>
    /// Gets the anchor from the certificate, if applicable.
    /// </summary>
    /// <param name="self">The certificate instance.</param>
    /// <returns>The anchor, or null.</returns>
    public static Anchor? Anchor(this CCertificate self) => self switch
    {
        ResignCommitteeColdCert resignCommitteeColdCert => resignCommitteeColdCert.Anchor,
        RegDrepCert regDrepCert => regDrepCert.Anchor,
        UpdateDrepCert updateDrepCert => updateDrepCert.Anchor,
        _ => null
    };
}
