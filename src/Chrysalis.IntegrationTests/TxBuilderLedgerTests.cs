using System.Globalization;
using System.Text.Json;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Network.Cbor.LocalStateQuery;
using Chrysalis.Network.MiniProtocols;
using Chrysalis.Network.Multiplexer;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Fees;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test;
using Chrysalis.Wallet.Models.Keys;
using Chrysalis.Wallet.Utils;
using Xunit;
using Env = Chrysalis.IntegrationTests.IntegrationEnvironment;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.IntegrationTests;

/// <summary>Transactions built by TxBuilder are accepted by the devnet's node. Every credential is the wallet's key hash.</summary>
public sealed class TxBuilderLedgerTests
{
    /// <summary>Registers, delegates, withdraws, proposes, registers and updates a pool, donates and deregisters: eleven transactions on one chain, each checked and accepted.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn])]
    [Trait("Category", "Integration")]
    public async Task TheLedgerTransactionsAreAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync(RunLedgerAsync, deadline.Token);
    }

    /// <summary>A template pays a token that only one wallet output holds and must select again to cover its change.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn])]
    [Trait("Category", "Integration")]
    public async Task ATemplateSelectsAgainAndIsAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync(RunTemplateAsync, deadline.Token);
    }

    /// <summary>A payment from two outputs of 75 tokens each leaves 150 tokens as change, more than one output may hold: the node accepts the split change.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn])]
    [Trait("Category", "Integration")]
    public async Task ASplitChangeIsAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync(RunSplitChangeAsync, deadline.Token);
    }

    /// <summary>A template registers the wallet's stake credential and delegates its vote in one transaction; a second transaction takes the credential off again, so that the chain is as it was.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn])]
    [Trait("Category", "Integration")]
    public async Task ATemplateCertificateIsAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync(RunTemplateCertificateAsync, deadline.Token);
    }

    /// <summary>A template mints a token of a native policy with metadata and a validity window taken from the node's tip, and pays the token out, so that the change stays ADA-only.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn])]
    [Trait("Category", "Integration")]
    public async Task ATemplateMintWithMetadataAndValidityIsAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync(RunTemplateMintAsync, deadline.Token);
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
        PoolRegistration Pool(ulong cost) => PoolRegistration.Create(new PoolId(chain.KeyHash), new Hash32(vrf), 0, cost, new CborRationalNumber(0, 1),
            account, CborList.Create([new KeyHash(chain.KeyHash)]), CborList.Create<Relay>([]), null);

        async Task StepAsync(int step, Func<TxBuilder, TxBuilder> configure, Func<TransactionBody, bool> holds)
        {
            PostMaryTransaction transaction = await chain.BuildAsync(step, configure, cancellationToken);
            chain.Require(step, holds(transaction.Body));
            _ = await chain.AcceptAsync(step, transaction, fromFunds: true, cancellationToken);
        }

        await StepAsync(1, b => b.AddRegisterStake(credential), body => body.Certificates?.Any(c => c is StakeRegistration) == true);
        await StepAsync(2, b => b.AddRegisterDRep(credential, drepDeposit), body => body.Certificates?.Any(c => c is RegDrepCert drep && drep.Coin == drepDeposit) == true);
        await StepAsync(3, b => b.AddVoteDelegation(credential, Abstain.Create()), body => body.Certificates?.Any(c => c is VoteDelegCert) == true);
        // The account holds nothing on a devnet that lives one call; the step proves acceptance and the vote-delegation rule, not a withdrawn amount.
        await StepAsync(4, b => b.AddWithdrawal(Convert.ToHexStringLower(account.Value.Span), 0), body => body.Withdrawals is { Count: 1 } withdrawals && withdrawals.Single().Value == 0);
        await StepAsync(5, b => b.AddProposal(ProposalProcedure.Create(proposalDeposit, account, InfoAction.Create(), Anchor.Create("https://example.invalid", new Hash32(new byte[32])))),
            body => body.ProposalProcedures?.Any(p => p.GovAction is InfoAction && p.Deposit == proposalDeposit) == true);
        // The state queries read the ledger, not the mempool: wait until step 5, and so the steps before it, is in the ledger.
        await chain.WaitForAsync(5, chain.Funds.Outref, cancellationToken);
        await QueryTheLedgerStateAsync(chain, credential, drepDeposit, cancellationToken);
        await StepAsync(6, b => b.AddRegisterPool(Pool(poolCost)), body => body.Certificates?.Any(c => c is PoolRegistration pool && pool.Cost == poolCost) == true);
        await StepAsync(7, b => b.AddUpdatePool(Pool(poolCost + 1)), body => body.Certificates?.Any(c => c is PoolRegistration pool && pool.Cost == poolCost + 1) == true);
        await StepAsync(8, b => b.SetDonation(donation), body => body.Donation == donation);
        await StepAsync(9, b => b.AddDeregisterStake(credential), body => body.Certificates?.Any(c => c is StakeDeregistration) == true);
        await StepAsync(10, b => b.AddRegisterStake(credential), body => body.Certificates?.Any(c => c is StakeRegistration) == true);
        await StepAsync(11, b => b.AddDeregisterStake(credential, keyDeposit), body => body.Certificates?.Any(c => c is UnRegCert cert && cert.Coin == keyDeposit) == true);
        await chain.WaitForAsync(11, chain.Funds.Outref, cancellationToken);
        chain.Finish();
    }

    // Steps 1 to 3 as the typed state queries read them from one snapshot, beside cardano-cli's stake-address-info on the same node:
    // registered with rewards 0 and in no pool, the vote with Abstain, a DRep that holds its deposit. The cli's answer names the wallet's
    // stake address, so it is not recorded. Then the proposals, and the stake distribution's pools beside the cli's stake-distribution.
    private static async Task QueryTheLedgerStateAsync(DevnetChain chain, Credential credential, ulong drepDeposit, CancellationToken cancellationToken)
    {
        await using NodeClient node = await NodeConnections.OpenAsync(cancellationToken);
        await using LedgerSnapshot state = await node.LocalStateQuery.AcquireSnapshotAsync(null, cancellationToken);
        StakeAccounts accounts = (await state.GetStakeAccountsAsync([credential], cancellationToken)).Accounts;
        Dictionary<Credential, DRep> votes = (await state.GetVoteDelegationsAsync([credential], cancellationToken)).DReps;
        Dictionary<Credential, DRepState> dreps = (await state.GetDRepStatesAsync([credential], cancellationToken)).States;
        List<GovActionState> proposals = (await state.GetProposalsAsync([], cancellationToken)).Proposals;
        StakeDistribution stake = (await state.GetStakeDistributionAsync(cancellationToken)).Distribution;
        (int exit, string output) = await chain.RunCliAsync("stake_address_info", ["latest", "query", "stake-address-info", "--address", WalletAddress.FromBytes((byte[])[0xe0, .. chain.KeyHash]).ToBech32(),
            "--socket-path", Env.Required(Env.Socket), "--testnet-magic", Env.NetworkMagic.ToString(CultureInfo.InvariantCulture), "--output-json"], cancellationToken);
        chain.Require(5, exit == 0);
        using JsonDocument cli = JsonDocument.Parse(output);
        JsonElement info = Assert.Single(cli.RootElement.EnumerateArray());
        chain.Require(5, accounts.Rewards.TryGetValue(credential, out ulong rewards) && rewards == 0 && info.GetProperty("rewardAccountBalance").GetUInt64() == rewards);
        chain.Require(5, !accounts.Delegations.ContainsKey(credential) && info.GetProperty("stakeDelegation").ValueKind == JsonValueKind.Null);
        chain.Require(5, votes.TryGetValue(credential, out DRep vote) && vote is Abstain && info.GetProperty("voteDelegation").GetString() == "alwaysAbstain");
        chain.Require(5, dreps.TryGetValue(credential, out DRepState? drep) && drep.Deposit == drepDeposit && drep.Anchor.Count == 0);
        // The proposals come from the copy taken at the epoch boundary, so step 5's may not be in it yet: only the reading is checked.
        chain.Require(5, proposals.TrueForAll(proposal => proposal.ProposedInEpoch <= proposal.ExpiresAfterEpoch));
        JsonElement pools = await OracleCli.QueryJsonAsync("rc-stake-distribution", cancellationToken, "stake-distribution", "--output-json");
        HashSet<PoolId> cliPools = [.. pools.EnumerateObject().Select(pool => new PoolId(Bech32Util.Decode(pool.Name).data))];
        chain.Require(5, cliPools.SetEquals(stake.Pools.Keys));
    }

    private static async Task RunTemplateAsync(PrivateKey key, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "template", cancellationToken);
        ProtocolParams pp = chain.Parameters;
        const ulong payment = 2_000_000, spare = 1_500_000;
        NativeScript paidScript = ScriptAll.Create(CborList.Create<NativeScript>([]));
        NativeScript otherScript = ScriptAll.Create(CborList.Create([paidScript]));
        string paidPolicy = paidScript.HashHex(), otherPolicy = otherScript.HashHex();
        OutputValue change = ((OutputValue)Lovelace.Create(payment)).WithToken(otherPolicy, "01", 1).WithToken(otherPolicy, "02", 1).WithToken(otherPolicy, "03", 1);
        ulong minimum = FeeEngine.MinLovelace(PostAlonzoTransactionOutput.Create(new AddressBytes(chain.AddressBytes), change), pp.AdaPerUTxOByte!.Value);
        // A holds the only paid token and is the larger of the two (the first selection takes the largest); with A alone the change is short of its minimum by 1 ADA and the fee above the fixed fee, which the spare B closes.
        OutputValue held = change.WithLovelace(payment + minimum + pp.MinFeeB!.Value - 1_000_000).WithToken(paidPolicy, "00", 1);
        PostMaryTransaction mint = await chain.BuildAsync(1, t => t.AddMint(PolicyId.Parse(paidPolicy), new() { ["00"] = 1 }, paidScript).AddMint(PolicyId.Parse(otherPolicy), new() { ["01"] = 1, ["02"] = 1, ["03"] = 1 }, otherScript)
            .PayAssets(chain.Address, held).PayLovelace(chain.Address, spare), cancellationToken);
        TransactionOutput[] outputs = [.. mint.Body.Outputs];
        ResolvedInput holder = DevnetChain.Output(mint, Array.FindIndex(outputs, output => output.Amount is LovelaceWithMultiAsset));
        ResolvedInput sparse = DevnetChain.Output(mint, DevnetChain.IndexOfLovelace(mint, spare));
        chain.Require(1, holder.Output.Amount.Lovelace > FeeEngine.MinLovelace(holder.Output, pp.AdaPerUTxOByte!.Value) && holder.Output.Amount.Lovelace > spare);
        _ = await chain.AcceptAsync(1, mint, fromFunds: true, cancellationToken);

        OutputValue paid = ((OutputValue)Lovelace.Create(payment)).WithToken(paidPolicy, "00", 1);
        CliSnapshotProvider provider = new(pp, [holder, sparse]);
        int attempts = 0;
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(provider).SetChangeAddress(chain.Address)
            .AddOutput((options, _) => { attempts++; options.To = "change"; options.Amount = paid; })
            .AddPreBuildHook((builder, _, _) =>
            {
                if (attempts == 1)
                {
                    chain.Require(2, builder.Inputs.Count == 1 && builder.Inputs[0].Index == holder.Outref.Index && builder.Inputs[0].TransactionId.AsSpan().SequenceEqual(holder.Outref.TransactionId.AsSpan()));
                }
            }).Build();
        PostMaryTransaction transaction = Assert.IsType<PostMaryTransaction>((await template(0, cancellationToken)).Value);
        chain.Require(2, attempts == 2 && provider.UtxoQueries == 1 && transaction.Body.Inputs.Count() == 2);
        _ = await chain.AcceptAsync(2, transaction, fromFunds: false, cancellationToken);
        await chain.WaitForAsync(2, DevnetChain.Output(transaction, 0).Outref, cancellationToken);
        chain.Finish();
    }

    private static async Task RunSplitChangeAsync(PrivateKey key, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "split_change", cancellationToken);
        ProtocolParams pp = chain.Parameters;
        NativeScript script = ScriptAll.Create(CborList.Create<NativeScript>([]));
        string policy = script.HashHex();
        string[] names = [.. Enumerable.Range(0, 150).Select(name => name.ToString("x64", CultureInfo.InvariantCulture))];
        OutputValue Held(string[] tokens) => tokens.Aggregate((OutputValue)Lovelace.Create(14_000_000), (value, name) => value.WithToken(policy, name, 1));
        PostMaryTransaction mint = await chain.BuildAsync(1, t => t.AddMint(PolicyId.Parse(policy), names.ToDictionary(name => name, _ => 1L), script)
            .PayAssets(chain.Address, Held(names[..75])).PayAssets(chain.Address, Held(names[75..])), cancellationToken);
        _ = await chain.AcceptAsync(1, mint, fromFunds: true, cancellationToken);

        List<ResolvedInput> held = [DevnetChain.Output(mint, 0), DevnetChain.Output(mint, 1)];
        Transaction built = await new TxBuilder(new CliSnapshotProvider(pp, held)).AddInput(held[0]).AddInput(held[1]).SetChangeAddress(chain.Address)
            .PayLovelace(chain.Address, 2_000_000).CompleteAsync(cancellationToken);
        PostMaryTransaction transaction = Assert.IsType<PostMaryTransaction>(built.Value);
        chain.Require(2, (ulong)CborSerializer.Serialize(Held(names)).Length > pp.MaxValueSize && transaction.Body.Outputs.Count() == 3);
        _ = await chain.AcceptAsync(2, transaction, fromFunds: false, cancellationToken);
        await chain.WaitForAsync(2, DevnetChain.Output(transaction, 2).Outref, cancellationToken);
        chain.Finish();
    }

    private static async Task RunTemplateCertificateAsync(PrivateKey key, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "template_certificate", cancellationToken);
        Credential credential = Credential.Create(0, new Hash28(chain.KeyHash));
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(chain.Parameters, [chain.Funds])).SetChangeAddress(chain.Address)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .AddCertificate((options, _) => options.Certificate = StakeRegistration.Create(credential))
            .AddCertificate((options, _) => options.Certificate = VoteDelegCert.Create(credential, Abstain.Create())).Build();
        chain.Stage(1);
        PostMaryTransaction registration = Assert.IsType<PostMaryTransaction>((await template(0, cancellationToken)).Value);
        chain.Require(1, registration.Body.Certificates is { Count: 2 } certificates && certificates.Any(c => c is StakeRegistration) && certificates.Any(c => c is VoteDelegCert));
        _ = await chain.AcceptAsync(1, registration, fromFunds: true, cancellationToken);
        await chain.WaitForAsync(1, chain.Funds.Outref, cancellationToken);

        // The credential is taken off again, as TheLedgerTransactionsAreAccepted registers it itself and the two tests share one chain in either order.
        PostMaryTransaction deregistration = await chain.BuildAsync(2, builder => builder.AddDeregisterStake(credential), cancellationToken);
        chain.Require(2, deregistration.Body.Certificates is { Count: 1 } removed && removed.Any(c => c is StakeDeregistration));
        _ = await chain.AcceptAsync(2, deregistration, fromFunds: true, cancellationToken);
        await chain.WaitForAsync(2, chain.Funds.Outref, cancellationToken);
        chain.Finish();
    }

    private static async Task RunTemplateMintAsync(PrivateKey key, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "template_mint", cancellationToken);
        NativeScript script = ScriptAll.Create(CborList.Create<NativeScript>([]));
        PolicyId policy = PolicyId.Parse(script.HashHex());
        OutputValue paid = ((OutputValue)Lovelace.Create(2_000_000)).WithToken(script.HashHex(), "00", 1);
        Metadata metadata = Metadata.Create(new Dictionary<ulong, TransactionMetadatum> { [674] = MetadatumText.Create("template mint") });
        ulong tip = (await OracleCli.QueryJsonAsync("rc-template-tip", cancellationToken, "tip")).GetProperty("slot").GetUInt64();
        ulong validFrom = tip - Math.Min(tip, 100), validTo = tip + 3000;
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(chain.Parameters, [chain.Funds])).SetChangeAddress(chain.Address)
            .SetNativeScript(_ => script).AddMint((options, _) => { options.Policy = policy; options.Assets["00"] = 1; })
            .AddOutput((options, _) => { options.To = "change"; options.Amount = paid; })
            .SetMetadata(_ => metadata).SetValidFrom(validFrom).SetValidTo(validTo).Build();
        chain.Stage(1);
        PostMaryTransaction transaction = Assert.IsType<PostMaryTransaction>((await template(0, cancellationToken)).Value);
        ConwayTransactionBody body = Assert.IsType<ConwayTransactionBody>(transaction.Body.Value);
        chain.Require(1, body.Mint is not null && body.AuxiliaryDataHash is not null && body.ValidityIntervalStart == validFrom && body.TimeToLive == validTo);
        _ = await chain.AcceptAsync(1, transaction, fromFunds: true, cancellationToken);
        await chain.WaitForAsync(1, chain.Funds.Outref, cancellationToken);
        chain.Finish();
    }

    private static async Task RunControlAsync(PrivateKey key, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "control", cancellationToken);
        const ulong fee = 400_000;
        // The change is the whole input less the fee: the key deposit that the registration owes is not taken out of it.
        byte[] scriptHash = [.. Enumerable.Repeat((byte)0x5c, 28)];
        PostMaryTransaction transaction = Assert.IsType<PostMaryTransaction>(TransactionBuilder.Create(chain.Parameters).AddInput(chain.Funds.Outref)
            .AddOutput(new OutputBuilder(chain.Address, Lovelace.Create(chain.Funds.Output.Amount.Lovelace - fee)))
            .AddCertificate(StakeRegistration.Create(Credential.Create(1, new Hash28(scriptHash)))).SetFee(fee).Build().Value);
        int[] path = await chain.RefuseAsync(1, transaction, cancellationToken);
        chain.Require(1, path is [1, 0, 6]);
        chain.Finish();
    }
}
