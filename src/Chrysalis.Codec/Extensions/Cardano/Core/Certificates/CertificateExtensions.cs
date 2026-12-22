using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using CCertificate = Chrysalis.Codec.Types.Cardano.Core.Certificates.Certificate;

namespace Chrysalis.Codec;

/// <summary>
/// Extension members for <see cref="CCertificate"/> to access certificate properties across types.
/// </summary>
public static class CertificateExtensions
{
    /// <summary>
    /// Certificate accessors across eras.
    /// </summary>
    /// <param name="self">The certificate instance.</param>
    extension(CCertificate self)
    {
        /// <summary>
        /// Gets the certificate type tag.
        /// </summary>
        /// <value>The type tag value.</value>
        public int Tag => self switch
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
            null => UnionRefusal.Default<int>(nameof(Certificate))
        };

        /// <summary>
        /// Gets the stake credential from the certificate, if applicable.
        /// </summary>
        /// <value>The stake credential, or null.</value>
        public Credential? StakeCredential => self switch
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
        /// <value>The DRep credential, or null.</value>
        public Credential? DRepCredential => self switch
        {
            RegDrepCert regDrepCert => regDrepCert.DRepCredential,
            UnRegDrepCert unRegDrepCert => unRegDrepCert.DRepCredential,
            UpdateDrepCert updateDrepCert => updateDrepCert.DRepCredential,
            _ => null
        };

        /// <summary>
        /// Gets the pool key hash from the certificate, if applicable.
        /// </summary>
        /// <value>The pool key hash bytes, or null.</value>
        public PoolId? PoolKeyHash => self switch
        {
            StakeDelegation stakeDelegation => (PoolId?)stakeDelegation.PoolKeyHash,
            PoolRegistration poolRegistration => poolRegistration.Operator,
            PoolRegistrationWithBlsKey poolRegistrationWithBlsKey => poolRegistrationWithBlsKey.Operator,
            PoolRetirement poolRetirement => poolRetirement.PoolKeyHash,
            StakeVoteDelegCert stakeVoteDelegCert => stakeVoteDelegCert.PoolKeyHash,
            StakeRegDelegCert stakeRegDelegCert => stakeRegDelegCert.PoolKeyHash,
            StakeVoteRegDelegCert stakeVoteRegDelegCert => stakeVoteRegDelegCert.PoolKeyHash,
            _ => null
        };

        /// <summary>
        /// Gets the coin deposit amount from the certificate, if applicable.
        /// </summary>
        /// <value>The coin amount, or null.</value>
        public ulong? Coin => self switch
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
        /// Gets the DRep from the certificate, if applicable.
        /// </summary>
        /// <value>The DRep, or null.</value>
        public DRep? DRep => self switch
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
        /// <value>The anchor, or null.</value>
        public Anchor? Anchor => self switch
        {
            ResignCommitteeColdCert resignCommitteeColdCert => resignCommitteeColdCert.Anchor,
            RegDrepCert regDrepCert => regDrepCert.Anchor,
            UpdateDrepCert updateDrepCert => updateDrepCert.Anchor,
            _ => null
        };
    }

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
}
