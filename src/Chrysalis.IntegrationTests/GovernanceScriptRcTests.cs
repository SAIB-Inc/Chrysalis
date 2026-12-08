using System.Text.Json;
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
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Wallet.Models.Keys;
using Xunit;
using Env = Chrysalis.IntegrationTests.IntegrationEnvironment;
using EvaluationResult = Chrysalis.Plutus.VM.Models.EvaluationResult;

namespace Chrysalis.IntegrationTests;

/// <summary>
/// The confirmed set-up of item 28 (plan 5.5), made once by the first test that needs it: the stake registrations of two public scripts, which are the return accounts
/// of the proposals, one info proposal for the DRep to vote on, and three fuel outputs, one for each script transaction, of at least 2,000 ADA so that the wallet stays tidy.
/// </summary>
public sealed class GovernanceSetUp
{
    internal const ulong FuelLovelace = 2_500_000_000;
    private static readonly ulong[] Offsets = [1, 2, 3];
    private Task? _ready;

    internal IReadOnlyList<ResolvedInput> Fuel { get; private set; } = [];

    internal GovActionId Proposal { get; private set; }

    internal Task EnsureAsync(DevnetChain chain, CancellationToken cancellationToken) => _ready ??= RunAsync(chain, cancellationToken);

    private async Task RunAsync(DevnetChain chain, CancellationToken cancellationToken)
    {
        ProposalProcedure info = ProposalProcedure.Create(chain.Parameters.GovernanceActionDeposit!.Value, DevnetScripts.AccountOf(DevnetScripts.Guard(2)), InfoAction.Create(6), GovernanceScriptRcTests.Evidence);
        PostMaryTransaction setup = await chain.BuildAsync(1, builder => builder.AddRegisterStake(DevnetScripts.CredentialOf(DevnetScripts.Guard(2))).AddRegisterStake(DevnetScripts.CredentialOf(DevnetScripts.Guard(3)))
            .AddProposal(info).PayLovelace(chain.Address, FuelLovelace + 1).PayLovelace(chain.Address, FuelLovelace + 2).PayLovelace(chain.Address, FuelLovelace + 3), cancellationToken);
        _ = await chain.AcceptAsync(1, setup, fromFunds: true, cancellationToken);
        Fuel = [.. Offsets.Select(extra => DevnetChain.Output(setup, DevnetChain.IndexOfLovelace(setup, FuelLovelace + extra)))];
        Proposal = GovActionId.Create(setup.Body.Hash, 0);
        await chain.WaitForAsync(1, Fuel[2].Outref, cancellationToken);
    }
}

/// <summary>
/// Item 28 of the release-candidate gate: on a devnet whose genesis constitution is a public script, the node accepts a vote witnessed by a V3 script (a DRep with a script credential)
/// and a proposal guarded by that constitution script, each built with TransactionBuilder and carrying the units Chrysalis computed, which Ogmios and the node confirm (plan 5.5, D10).
/// </summary>
public sealed class GovernanceScriptRcTests(GovernanceSetUp setUp) : IClassFixture<GovernanceSetUp>
{
    internal static readonly Anchor Evidence = Anchor.Create("https://example.invalid", new Hash32(new byte[32]));
    private const ulong Fee = 2_000_000;

    /// <summary>The node's constitution is the script devnet.sh puts into the genesis.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output])]
    [Trait("Category", "Integration")]
    public async Task TheGenesisConstitutionIsTheRcScript()
    {
        Env.RequireDevnet();
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(1));
        await OracleCli.RecordVersionAsync(deadline.Token);
        JsonElement constitution = await OracleCli.QueryJsonAsync("rc-constitution", deadline.Token, "constitution");
        string expected = DevnetScripts.Guard(0).HashHex();
        Assert.True(constitution.TryGetProperty("script", out JsonElement script) && string.Equals(script.GetString(), expected, StringComparison.OrdinalIgnoreCase),
            "The genesis constitution's script is not " + expected + ".");
    }

    /// <summary>A DRep whose credential is a V3 script registers (certifying redeemer) and votes (voting redeemer), each transaction on its own confirmed fuel.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn, Env.OgmiosUrl])]
    [Trait("Category", "Integration")]
    public async Task AScriptDRepsVoteIsAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync(RunVoteAsync, deadline.Token);
    }

    /// <summary>A parameter-change proposal whose policy is the constitution script, with the proposing redeemer.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn, Env.OgmiosUrl])]
    [Trait("Category", "Integration")]
    public async Task AConstitutionGuardedProposalIsAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync(RunProposalAsync, deadline.Token);
    }

    // One governance script transaction on a fuel output (D10): built with TransactionBuilder, its units measured by EvaluateTx at the node's cost models and protocol version,
    // carrying them with a computed integrity hash; the node must accept it. Returns it.
    private static async Task<PostMaryTransaction> ScriptStepAsync(DevnetChain chain, int step, ResolvedInput fuel, ulong deposit, Script script, int tag, PlutusData redeemer,
        Func<TransactionBuilder, TransactionBuilder> add, CancellationToken cancellationToken)
    {
        PostMaryTransaction Build(ExUnits units) => add(TransactionBuilder.Create(chain.Parameters).AddInput(fuel.Outref).AddCollateral(fuel.Outref).SetFee(Fee).AddPlutusScript(script)
            .AddOutput(chain.Address, Lovelace.FromAmount(fuel.Output.Amount().Lovelace() - Fee - deposit)).SetRedeemers(RedeemerList.Create([RedeemerEntry.Create(tag, 0, redeemer, units)])))
            .ComputeAndSetScriptDataHash([script]).Build();
        chain.Stage(step);
        PostMaryTransaction draft = Build(ExUnits.Create(0, 0));
        EvaluationResult measured = Assert.Single(ScriptContextBuilder.EvaluateTx(Assert.IsType<ConwayTransactionBody>(draft.Body.Value), Assert.IsType<PostAlonzoTransactionWitnessSet>(draft.Witnesses.Value),
            [fuel], null, chain.Parameters.CostModelsForScriptLanguage, (int)chain.Parameters.ProtocolVersion!.Value.Major));
        ExUnits units = ExUnits.Create(measured.ExUnits.Mem, measured.ExUnits.Steps);
        PostMaryTransaction transaction = Build(units);
        _ = await chain.AcceptScriptAsync(step, transaction, memory => Task.FromResult(Build(DevnetChain.Less(units, memory))), 3, script.Bytes(), cancellationToken);
        return transaction;
    }

    private async Task RunVoteAsync(PrivateKey key, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "vote", cancellationToken);
        await setUp.EnsureAsync(chain, cancellationToken);
        Script drep = DevnetScripts.Guard(1);
        ulong deposit = chain.Parameters.DRepDeposit!.Value;
        VotingProcedures votes = new(new() { [Voter.Create(3, new Hash28(drep.Hash()))] = new GovActionIdVotingProcedure(new() { [setUp.Proposal] = VotingProcedure.Create(1, null) }) });
        PostMaryTransaction registration = await ScriptStepAsync(chain, 2, setUp.Fuel[0], deposit, drep, 2, PlutusInt.Create(3),
            builder => builder.AddCertificate(RegDrepCert.Create(16, DevnetScripts.CredentialOf(drep), deposit, null)), cancellationToken);
        await chain.WaitForAsync(2, DevnetChain.Output(registration, 0).Outref, cancellationToken);
        PostMaryTransaction vote = await ScriptStepAsync(chain, 3, setUp.Fuel[1], 0, drep, 4, PlutusInt.Create(4), builder => builder.SetVotingProcedures(votes), cancellationToken);
        await chain.WaitForAsync(3, DevnetChain.Output(vote, 0).Outref, cancellationToken);
        chain.Finish();
    }

    private async Task RunProposalAsync(PrivateKey key, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "proposal", cancellationToken);
        await setUp.EnsureAsync(chain, cancellationToken);
        Script constitution = DevnetScripts.Guard(0);
        ulong deposit = chain.Parameters.GovernanceActionDeposit!.Value;
        ProposalProcedure proposal = ProposalProcedure.Create(deposit, DevnetScripts.AccountOf(DevnetScripts.Guard(3)),
            ParameterChangeAction.Create(0, ConwayProtocolParamUpdate.Create(minPoolCost: chain.Parameters.MinPoolCost!.Value + 1), null, new ScriptHash(constitution.Hash())), Evidence);
        PostMaryTransaction accepted = await ScriptStepAsync(chain, 2, setUp.Fuel[2], deposit, constitution, 5, PlutusInt.Create(5), builder => builder.AddProposalProcedure(proposal), cancellationToken);
        await chain.WaitForAsync(2, DevnetChain.Output(accepted, 0).Outref, cancellationToken);
        chain.Finish();
    }
}
