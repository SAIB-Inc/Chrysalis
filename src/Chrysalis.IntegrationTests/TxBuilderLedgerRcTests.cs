using Chrysalis.Codec;
using Chrysalis.Codec.Extensions.Cardano.Core.Common;
using Chrysalis.Codec.Extensions.Cardano.Core.Transaction;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Fees;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test;
using Chrysalis.Wallet.Models.Keys;
using Xunit;
using Env = Chrysalis.IntegrationTests.IntegrationEnvironment;

namespace Chrysalis.IntegrationTests;

/// <summary>Item 25 of the release-candidate gate: transactions built by TxBuilder are accepted by the devnet's node (plan 5.3). Every credential is the wallet's key hash.</summary>
public sealed class TxBuilderLedgerRcTests
{
    /// <summary>Registers, delegates, withdraws, proposes, registers and updates a pool, donates and deregisters: eleven transactions on one chain, each checked and accepted.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn])]
    [Trait("Category", "Integration")]
    public async Task TheLedgerTransactionsAreAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync(RunLedgerAsync, deadline.Token);
    }

    /// <summary>Issue 373's shape: a template pays a token that only one wallet output holds and must select again to cover its change.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn])]
    [Trait("Category", "Integration")]
    public async Task ATemplateSelectsAgainAndIsAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync(RunTemplateAsync, deadline.Token);
    }

    /// <summary>A stake registration that pays no deposit is refused for the value it does not conserve: the control of the first case.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn])]
    [Trait("Category", "Integration")]
    public async Task AMissingDepositIsRefused()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync(RunControlAsync, deadline.Token);
    }

    private static async Task RunLedgerAsync(PrivateKey key, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "ledger", cancellationToken);
        ProtocolParams pp = chain.Parameters;
        ulong keyDeposit = pp.KeyDeposit!.Value, drepDeposit = pp.DRepDeposit!.Value, proposalDeposit = pp.GovernanceActionDeposit!.Value, poolCost = pp.MinPoolCost!.Value;
        const ulong donation = 1_000_000;
        Credential credential = Credential.Create(0, new Hash28(chain.KeyHash));
        RewardAccount account = new((byte[])[0xe0, .. chain.KeyHash]);
        byte[] vrf = [.. Enumerable.Repeat((byte)0x77, 32)];
        PoolRegistration Pool(ulong cost) => PoolRegistration.Create(3, new PoolId(chain.KeyHash), new Hash32(vrf), 0, cost, new CborRationalNumber(0, 1),
            account, CborList.Create([new KeyHash(chain.KeyHash)]), CborList.Create<Relay>([]), null);

        async Task StepAsync(int step, Func<TxBuilder, TxBuilder> configure, Func<TransactionBody, bool> holds)
        {
            PostMaryTransaction transaction = await chain.BuildAsync(step, configure, cancellationToken);
            chain.Require(step, holds(transaction.Body));
            _ = await chain.AcceptAsync(step, transaction, fromFunds: true, cancellationToken);
        }

        await StepAsync(1, b => b.AddRegisterStake(credential), body => body.Certificates?.Any(c => c is StakeRegistration) == true);
        await StepAsync(2, b => b.AddRegisterDRep(credential, drepDeposit), body => body.Certificates?.Any(c => c is RegDrepCert drep && drep.Coin == drepDeposit) == true);
        await StepAsync(3, b => b.AddVoteDelegation(credential, Abstain.Create(2)), body => body.Certificates?.Any(c => c is VoteDelegCert) == true);
        // D6: the account holds nothing on a devnet that lives one call; the step proves acceptance and the vote-delegation rule, not a withdrawn amount.
        await StepAsync(4, b => b.AddWithdrawal(Convert.ToHexStringLower(account.Value.Span), 0), body => body.Withdrawals() is { Count: 1 } withdrawals && withdrawals.Values.Single() == 0);
        await StepAsync(5, b => b.AddProposal(ProposalProcedure.Create(proposalDeposit, account, InfoAction.Create(6), Anchor.Create("https://example.invalid", new Hash32(new byte[32])))),
            body => body.ProposalProcedures?.Any(p => p.GovAction is InfoAction && p.Deposit == proposalDeposit) == true);
        await StepAsync(6, b => b.AddRegisterPool(Pool(poolCost)), body => body.Certificates?.Any(c => c is PoolRegistration pool && pool.Cost == poolCost) == true);
        await StepAsync(7, b => b.AddUpdatePool(Pool(poolCost + 1)), body => body.Certificates?.Any(c => c is PoolRegistration pool && pool.Cost == poolCost + 1) == true);
        await StepAsync(8, b => b.SetDonation(donation), body => body.Donation == donation);
        await StepAsync(9, b => b.AddDeregisterStake(credential), body => body.Certificates?.Any(c => c is StakeDeregistration) == true);
        await StepAsync(10, b => b.AddRegisterStake(credential), body => body.Certificates?.Any(c => c is StakeRegistration) == true);
        await StepAsync(11, b => b.AddDeregisterStake(credential, keyDeposit), body => body.Certificates?.Any(c => c is UnRegCert cert && cert.Coin == keyDeposit) == true);
        await chain.WaitForAsync(11, chain.Funds.Outref, cancellationToken);
        chain.Finish();
    }

    private static async Task RunTemplateAsync(PrivateKey key, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "template", cancellationToken);
        ProtocolParams pp = chain.Parameters;
        const ulong payment = 2_000_000, spare = 1_500_000;
        NativeScript paidScript = ScriptAll.Create(1, CborList.Create<NativeScript>([]));
        NativeScript otherScript = ScriptAll.Create(1, CborList.Create([paidScript]));
        string paidPolicy = paidScript.HashHex(), otherPolicy = otherScript.HashHex();
        OutputValue change = ((OutputValue)Lovelace.Create(payment)).WithToken(otherPolicy, "01", 1).WithToken(otherPolicy, "02", 1).WithToken(otherPolicy, "03", 1);
        ulong minimum = FeeEngine.MinLovelace(PostAlonzoTransactionOutput.Create(new Address(chain.AddressBytes), change), pp.AdaPerUTxOByte!.Value);
        // A holds the only paid token and is the larger of the two (the first selection takes the largest); with A alone the change is short of its minimum by 1 ADA and the fee above the fixed fee, which the spare B closes.
        OutputValue held = change.WithLovelace(payment + minimum + pp.MinFeeB!.Value - 1_000_000).WithToken(paidPolicy, "00", 1);
        PostMaryTransaction mint = await chain.BuildAsync(1, t => t.AddMint(PolicyId.Parse(paidPolicy), new() { ["00"] = 1 }, paidScript).AddMint(PolicyId.Parse(otherPolicy), new() { ["01"] = 1, ["02"] = 1, ["03"] = 1 }, otherScript)
            .PayAssets(chain.Address, held).PayLovelace(chain.Address, spare), cancellationToken);
        TransactionOutput[] outputs = [.. mint.Body.Outputs];
        ResolvedInput holder = DevnetChain.Output(mint, Array.FindIndex(outputs, output => output.Amount() is LovelaceWithMultiAsset));
        ResolvedInput sparse = DevnetChain.Output(mint, DevnetChain.IndexOfLovelace(mint, spare));
        chain.Require(1, holder.Output.Amount().Lovelace() > FeeEngine.MinLovelace(holder.Output, pp.AdaPerUTxOByte!.Value) && holder.Output.Amount().Lovelace() > spare);
        _ = await chain.AcceptAsync(1, mint, fromFunds: true, cancellationToken);

        OutputValue paid = ((OutputValue)Lovelace.Create(payment)).WithToken(paidPolicy, "00", 1);
        CliSnapshotProvider provider = new(pp, [holder, sparse]);
        int attempts = 0;
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(provider).SetChangeAddress(chain.Address)
            .AddOutput((options, _, _) => { attempts++; options.To = "change"; options.Amount = paid; })
            .SetPreBuildHook((builder, _, _) =>
            {
                if (attempts == 1)
                {
                    chain.Require(2, builder.Inputs.Count == 1 && builder.Inputs[0].Index == holder.Outref.Index && builder.Inputs[0].TransactionId.AsSpan().SequenceEqual(holder.Outref.TransactionId.AsSpan()));
                }
            }).Build();
        PostMaryTransaction transaction = Assert.IsType<PostMaryTransaction>((await template(0)).Value);
        chain.Require(2, attempts == 2 && provider.UtxoQueries == 1 && transaction.Body.Inputs.Count() == 2);
        _ = await chain.AcceptAsync(2, transaction, fromFunds: false, cancellationToken);
        await chain.WaitForAsync(2, DevnetChain.Output(transaction, 0).Outref, cancellationToken);
        chain.Finish();
    }

    private static async Task RunControlAsync(PrivateKey key, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "control", cancellationToken);
        const ulong fee = 400_000;
        // The change is the whole input less the fee: the key deposit that the registration owes is not taken out of it.
        byte[] scriptHash = [.. Enumerable.Repeat((byte)0x5c, 28)];
        PostMaryTransaction transaction = TransactionBuilder.Create(chain.Parameters).AddInput(chain.Funds.Outref)
            .AddOutput(chain.Address, Lovelace.FromAmount(chain.Funds.Output.Amount().Lovelace() - fee))
            .AddCertificate(StakeRegistration.Create(0, Credential.Create(1, new Hash28(scriptHash)))).SetFee(fee).Build();
        int[] path = await chain.RefuseAsync(1, transaction, cancellationToken);
        chain.Require(1, path is [1, 0, 6]);
        chain.Finish();
    }
}
