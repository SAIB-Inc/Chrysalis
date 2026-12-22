using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Xunit;

namespace Chrysalis.Tx.Test.Fees;

public sealed class CertificateCredentialTests
{
    private static readonly string Hash28 = "581C" + new string('A', 56);
    private static readonly string Hash32 = "5820" + new string('B', 64);
    private static readonly byte[] GenesisWire = Convert.FromHexString($"8405{Hash28}{Hash28}{Hash32}");

    [Fact]
    public void AllCertificateVariantsHaveADeliberateWitnessRule()
    {
        Credential author = Credential.Create(1, new Hash28(new byte[28]));
        Credential hot = Credential.Create(0, new Hash28(Enumerable.Repeat((byte)1, 28).ToArray()));
        PoolId pool = new([.. Enumerable.Repeat((byte)2, 28)]);
        Abstain drep = Abstain.Create(2);
        (Certificate Certificate, string Rule)[] cases =
        [
            (StakeRegistration.Create(0, author), "none"),
            (StakeDeregistration.Create(1, author), "author"),
            (StakeDelegation.Create(2, author, pool), "author"),
            (PoolRegistration.Read(Convert.FromHexString($"8A03{Hash28}{Hash32}0000D81E82011864581DE0{new string('0', 56)}8080F6")), "none"),
            (PoolRetirement.Create(4, pool, 1), "none"),
            (GenesisKeyDelegation.Read(GenesisWire), "reject"),
            (MoveInstantaneousRewardsCert.Read(Convert.FromHexString("820682001A004C4B40")), "reject"),
            (RegCert.Create(7, author, 1), "author"),
            (UnRegCert.Create(8, author, 1), "author"),
            (VoteDelegCert.Create(9, author, drep), "author"),
            (StakeVoteDelegCert.Create(10, author, pool, drep), "author"),
            (StakeRegDelegCert.Create(11, author, pool, 1), "author"),
            (VoteRegDelegCert.Create(12, author, drep, 1), "author"),
            (StakeVoteRegDelegCert.Create(13, author, pool, drep, 1), "author"),
            (AuthCommitteeHotCert.Create(14, author, hot), "author"),
            (ResignCommitteeColdCert.Create(15, author, null), "author"),
            (RegDrepCert.Create(16, author, 1, null), "author"),
            (UnRegDrepCert.Create(17, author, 1), "author"),
            (UpdateDrepCert.Create(18, author, null), "author"),
            (PoolRegistrationWithBlsKey.Read(Convert.FromHexString($"8B03{Hash28}{Hash32}F60000D81E82011864581DE0{new string('0', 56)}8080F6")), "none")
        ];
        Assert.Equal(typeof(Certificate).GetConstructors().Where(c => c.GetParameters().Length == 1)
            .Select(c => c.GetParameters()[0].ParameterType.Name).Order(StringComparer.Ordinal),
            cases.Select(c => c.Certificate.Value!.GetType().Name).Order(StringComparer.Ordinal));
        foreach ((Certificate certificate, string rule) in cases)
        {
            if (rule == "reject")
            {
                Assert.Throws<NotSupportedException>(() => CertificateCredential.WitnessCredential(certificate));
            }
            else if (rule == "author")
            {
                Credential actual = Assert.IsType<Credential>(CertificateCredential.WitnessCredential(certificate));
                Assert.Equal(author.Raw.ToArray(), actual.Raw.ToArray());
            }
            else
            {
                Assert.Null(CertificateCredential.WitnessCredential(certificate));
            }
        }

        Assert.Multiple(
        [
            .. cases.Select<(Certificate Certificate, string Rule), Action>((row, index) => () =>
            {
                string name = row.Certificate.Value!.GetType().Name;
                Assert.Equal((name, row.Certificate.Value is PoolRegistrationWithBlsKey ? 3 : index), (name, row.Certificate.Tag));
            }),
            () => Assert.Equal((nameof(StakeVoteDelegCert), Convert.ToHexString(author.Raw.Span)),
                (nameof(StakeVoteDelegCert), cases[10].Certificate.StakeCredential is { } credential ? Convert.ToHexString(credential.Raw.Span) : null)),
            () => Assert.Equal((nameof(StakeRegistration), null),
                (nameof(StakeRegistration), cases[0].Certificate.PoolKeyHash)),
            () => Assert.Equal((nameof(StakeDelegation), Convert.ToHexString(pool.AsSpan())),
                (nameof(StakeDelegation), Convert.ToHexString(cases[2].Certificate.PoolKeyHash!.Value.AsSpan()))),
            () => Assert.Equal((nameof(PoolRegistration), new string('A', 56)),
                (nameof(PoolRegistration), cases[3].Certificate.PoolKeyHash is { } registeredPool ? Convert.ToHexString(registeredPool.AsSpan()) : null)),
            () => Assert.Equal((nameof(PoolRegistrationWithBlsKey), new string('A', 56)),
                (nameof(PoolRegistrationWithBlsKey), cases[19].Certificate.PoolKeyHash is { } registeredBlsPool ? Convert.ToHexString(registeredBlsPool.AsSpan()) : null))
        ]);
    }

    [Fact]
    public void FindScriptUsesTheCertificateWitnessCredential()
    {
        ConwayTransactionBody resign = ConwayTransactionBody.Read(Convert.FromHexString($"A40080018002000481830F8201{Hash28}F6"));
        ConwayTransactionBody genesis = ConwayTransactionBody.Read((byte[])[0xA4, 0, 0x80, 1, 0x80, 2, 0, 4, 0x81, .. GenesisWire]);
        DataLookupTable lookup = DataLookupTable.FromTransaction(PostAlonzoTransactionWitnessSet.Read(new byte[] { 0xA0 }), []);
        RedeemerInfo redeemer = new(2, 0, [], 0, 0);

        Assert.Multiple(
            () => Assert.EndsWith(Hash28[4..], Assert.Throws<InvalidOperationException>(() =>
                ScriptContextBuilder.FindScript(redeemer, resign, [], lookup)).Message, StringComparison.Ordinal),
            () => _ = Assert.Throws<NotSupportedException>(() => ScriptContextBuilder.FindScript(redeemer, genesis, [], lookup)));
    }
}
