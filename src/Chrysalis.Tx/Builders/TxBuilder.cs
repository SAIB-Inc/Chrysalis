using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Fees;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Utils;

namespace Chrysalis.Tx.Builders;

/// <summary>
/// Mid-level fluent transaction builder with automatic balancing.
/// Sits between the low-level <see cref="TransactionBuilder"/> (manual everything)
/// and the high-level <see cref="TransactionTemplateBuilder{T}"/> (parametric templates).
/// Call <see cref="CompleteAsync(CancellationToken)"/> to auto-balance with coin selection, fee calculation,
/// change output, and collateral handling.
/// </summary>
public class TxBuilder
{
    private readonly ICardanoDataProvider _provider;
    private NetworkType? _network; // read once: a provider may look its network up on every read
    private SlotNetworkConfig? _slotConfig;

    // The fee the last two unbalanced rounds of Balance needed, for the text of a fee structure that did not settle.
    internal ulong? EarlierFee { get; private set; }
    internal ulong? LaterFee { get; private set; }

    // Always included.
    private readonly List<InputDirective> _explicitInputs = [];

    // Spent only to cover a deficit or to give a transaction with no input its first one.
    private readonly List<ResolvedInput> _unspentOutputs = [];

    private readonly List<ResolvedInput> _referenceInputs = [];

    private readonly List<OutputDirective> _outputDirectives = [];

    private readonly List<MintDirective> _mintDirectives = [];

    private readonly List<CertificateDirective> _certificateDirectives = [];
    private HashSet<PoolId>? _registeredPools;

    private readonly List<WithdrawalDirective> _withdrawalDirectives = [];

    private readonly List<Script> _providedScripts = [];
    private readonly List<PlutusData> _providedDatums = [];

    // Auto-selected from the UTxO pool when none is provided.
    private List<ResolvedInput>? _collateralPool;

    private string? _changeAddress;
    private string? _fromAddress;
    private ulong? _validFrom;
    private ulong? _validUntil;
    private int? _networkId;
    private Era? _era;
    private readonly List<KeyHash> _requiredSigners = [];
    private readonly Dictionary<ulong, TransactionMetadatum> _metadata = [];
    private CoinSelectionStrategy _coinSelectionStrategy = CoinSelectionStrategy.LargestFirst;

    private VotingProcedures? _votingProcedures;
    private readonly List<ProposalProcedure> _proposals = [];
    private ulong? _treasuryValue;
    private ulong? _donation;

    private ulong _feePadding;
    private ulong? _minimumFee;

    private Func<Transaction, IReadOnlyList<ResolvedInput>, CancellationToken, Task<IReadOnlyList<Plutus.VM.Models.EvaluationResult>>>? _evaluator;

    /// <summary>Creates a new mid-level transaction builder with a data provider.</summary>
    public TxBuilder(ICardanoDataProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _provider = provider;
    }

    private NetworkType Network => _network ??= _provider.NetworkType;

    /// <summary>Explicitly spend a UTxO with no redeemer: a key's, or a native script's.</summary>
    /// <remarks>With no collateral given, the UTxO can also serve as collateral when the other UTxOs do not suffice; see <see cref="ProvideCollateral(IEnumerable{ResolvedInput})"/>.</remarks>
    /// <exception cref="InvalidOperationException">The builder already spends this UTxO (the same transaction id and index).</exception>
    public TxBuilder AddInput(ResolvedInput utxo)
    {
        ArgumentNullException.ThrowIfNull(utxo);
        return Spend(new InputDirective(utxo, null, null));
    }

    /// <summary>Explicitly spend a script UTxO with redeemer. Auto-detects script from the spent and reference inputs.</summary>
    /// <exception cref="InvalidOperationException">The builder already spends this UTxO (the same transaction id and index).</exception>
    public TxBuilder AddInput(ResolvedInput utxo, ICborType redeemer)
    {
        ArgumentNullException.ThrowIfNull(utxo);
        ArgumentNullException.ThrowIfNull(redeemer);
        return Spend(new InputDirective(utxo, ToPlutusData(redeemer), null));
    }

    /// <summary>Explicitly spend a script UTxO with redeemer and explicit datum (for datum-hash UTxOs).</summary>
    /// <exception cref="ArgumentException">The UTxO holds an inline datum: the ledger refuses a datum in the witness set that nothing asks for.</exception>
    /// <exception cref="InvalidOperationException">The builder already spends this UTxO (the same transaction id and index).</exception>
    public TxBuilder AddInput(ResolvedInput utxo, ICborType redeemer, ICborType datum)
    {
        ArgumentNullException.ThrowIfNull(utxo);
        ArgumentNullException.ThrowIfNull(redeemer);
        ArgumentNullException.ThrowIfNull(datum);
        if (utxo.Output is PostAlonzoTransactionOutput { Datum: InlineDatumOption })
        {
            throw new ArgumentException("The UTxO holds an inline datum, which the script reads from it: a datum given beside it would stand in the witness set, where the ledger refuses a datum that nothing asks for. Spend it with AddInput(utxo, redeemer), and where an output names that datum by its hash, add it with ProvideDatum(datum).", nameof(datum));
        }
        return Spend(new InputDirective(utxo, ToPlutusData(redeemer), ToPlutusData(datum)));
    }

    // The same UTxO twice would be counted twice and written into the body twice.
    private TxBuilder Spend(InputDirective directive)
    {
        if (_explicitInputs.Exists(other => InputComparer.Compare(other.Utxo.Outref, directive.Utxo.Outref) == 0))
        {
            throw TransactionBuilderExtensions.DuplicateInput(directive.Utxo.Outref);
        }
        _explicitInputs.Add(directive);
        return this;
    }

    /// <summary>Provide UTxO pool for coin selection (spent only to cover a deficit or to give a transaction with no input its first one).</summary>
    public TxBuilder AddUnspentOutputs(IEnumerable<ResolvedInput> utxos)
    {
        ArgumentNullException.ThrowIfNull(utxos);
        _unspentOutputs.AddRange(utxos);
        return this;
    }

    /// <summary>Add a non-spending reference input (for script validation).</summary>
    public TxBuilder AddReferenceInput(ResolvedInput utxo)
    {
        _referenceInputs.Add(utxo);
        return this;
    }

    /// <summary>Pay ADA to an address. An amount below the output's minimum is raised to it.</summary>
    public TxBuilder PayLovelace(string bech32Address, ulong lovelace)
    {
        _outputDirectives.Add(new OutputDirective(bech32Address, Lovelace.Create(lovelace)));
        return this;
    }

    /// <summary>Pay value (ADA + tokens) to an address. An amount below the output's minimum is raised to it.</summary>
    public TxBuilder PayAssets(string bech32Address, OutputValue value)
    {
        _outputDirectives.Add(new OutputDirective(bech32Address, value));
        return this;
    }

    /// <summary>Lock ADA at a script address with an inline datum. An amount below the output's minimum is raised to it.</summary>
    public TxBuilder LockLovelace<T>(string bech32Address, ulong lovelace, T datum) where T : ICborType
    {
        _outputDirectives.Add(new OutputDirective(bech32Address, Lovelace.Create(lovelace), CborSerializer.Serialize(datum)));
        return this;
    }

    /// <summary>Lock value at a script address with an inline datum. An amount below the output's minimum is raised to it.</summary>
    public TxBuilder LockAssets<T>(string bech32Address, OutputValue value, T datum) where T : ICborType
    {
        _outputDirectives.Add(new OutputDirective(bech32Address, value, CborSerializer.Serialize(datum)));
        return this;
    }

    /// <summary>Lock value at a script address with an inline datum and script reference. An amount below the output's minimum is raised to it.</summary>
    public TxBuilder LockAssets<T>(string bech32Address, OutputValue value, T datum, Script scriptRef) where T : ICborType
    {
        _outputDirectives.Add(new OutputDirective(bech32Address, value, CborSerializer.Serialize(datum), scriptRef));
        return this;
    }

    /// <summary>Add a raw transaction output (escape hatch).</summary>
    public TxBuilder AddOutput(TransactionOutput output)
    {
        _outputDirectives.Add(new OutputDirective(output));
        return this;
    }

    /// <summary>
    /// Deploy a script as a reference UTxO at a burn address, which no key can spend: the ADA in that output is lost for good.
    /// That ADA is the output's minimum, the protocol parameter <see cref="ProtocolParams.AdaPerUTxOByte"/> times (160 + the output's size in bytes),
    /// so about that parameter times the script's size: some 22 ADA for a 5,000-byte script at 4,310 lovelace a byte.
    /// To deploy where the ADA can be spent again, use <see cref="DeployScript(Script, string)"/>.
    /// </summary>
    public TxBuilder DeployScript(Script script)
    {
        _outputDirectives.Add(new OutputDirective([], Lovelace.Create(0), datumCbor: null, script) { Burn = true });
        return this;
    }

    /// <summary>Deploy a script as a reference UTxO at a specified address.</summary>
    public TxBuilder DeployScript(Script script, string bech32Address)
    {
        _outputDirectives.Add(new OutputDirective(bech32Address, Lovelace.Create(0), datumCbor: null, script));
        return this;
    }

    /// <summary>Mint/burn assets with a Plutus script. <paramref name="assets"/> maps asset name in hex to quantity: a key "0001" is the two bytes 00 01, not the text. The ledger runs a policy once, so a later redeemer for the same policy replaces the earlier one.</summary>
    public TxBuilder AddMint(PolicyId policy, Dictionary<string, long> assets, Script script, ICborType redeemer)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(redeemer);
        _mintDirectives.Add(new MintDirective(policy, assets, script, null, ToPlutusData(redeemer)));
        return this;
    }

    /// <summary>Mint/burn assets with a native script. <paramref name="assets"/> maps asset name in hex to quantity: a key "0001" is the two bytes 00 01, not the text.</summary>
    public TxBuilder AddMint(PolicyId policy, Dictionary<string, long> assets, NativeScript script)
    {
        ArgumentNullException.ThrowIfNull(assets);
        _mintDirectives.Add(new MintDirective(policy, assets, null, script, null));
        return this;
    }

    /// <summary>Mint/burn assets with a reference script. <paramref name="assets"/> maps asset name in hex to quantity: a key "0001" is the two bytes 00 01, not the text. The ledger runs a policy once, so a later redeemer for the same policy replaces the earlier one.</summary>
    public TxBuilder AddMint(PolicyId policy, Dictionary<string, long> assets, ScriptHash scriptHash, ICborType redeemer)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(redeemer);
        _mintDirectives.Add(new MintDirective(policy, assets, null, null, ToPlutusData(redeemer)) { ScriptRefHash = scriptHash });
        return this;
    }

    /// <summary>Delegate stake credential to a pool.</summary>
    public TxBuilder AddDelegation(Credential delegator, PoolId pool)
    {
        Certificate cert = StakeDelegation.Create(delegator, pool);
        _certificateDirectives.Add(new CertificateDirective(cert));
        return this;
    }

    /// <summary>Delegate stake credential to a pool with script witness.</summary>
    public TxBuilder AddDelegation(Credential delegator, PoolId pool, Script script, ICborType redeemer)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        Certificate cert = StakeDelegation.Create(delegator, pool);
        _certificateDirectives.Add(new CertificateDirective(cert, script, ToPlutusData(redeemer)));
        return this;
    }

    /// <summary>Register a stake credential with the certificate that states no deposit, which TxBuilder refuses from protocol version 12 (<see cref="TransactionRule.CertificateWithoutDeposit"/>): there use <see cref="AddRegisterStake(Credential, ulong)"/>.</summary>
    public TxBuilder AddRegisterStake(Credential credential)
    {
        _certificateDirectives.Add(new CertificateDirective(StakeRegistration.Create(credential)));
        return this;
    }

    /// <summary>Register a stake credential and state the deposit it pays, the protocol parameters' <c>KeyDeposit</c>. The credential's key signs; for a script give <see cref="AddCertificate(Certificate, Script, ICborType)"/> a <see cref="RegCert"/>.</summary>
    public TxBuilder AddRegisterStake(Credential credential, ulong deposit)
    {
        _certificateDirectives.Add(new CertificateDirective(RegCert.Create(credential, deposit)));
        return this;
    }

    /// <summary>Deregister a stake credential with the certificate that states no deposit, which TxBuilder refuses from protocol version 12 (<see cref="TransactionRule.CertificateWithoutDeposit"/>): there use <see cref="AddDeregisterStake(Credential, ulong)"/>.</summary>
    public TxBuilder AddDeregisterStake(Credential credential)
    {
        _certificateDirectives.Add(new CertificateDirective(StakeDeregistration.Create(credential)));
        return this;
    }

    /// <summary>Deregister a stake credential with script witness, with the certificate that states no deposit, which TxBuilder refuses from protocol version 12: there use <see cref="AddDeregisterStake(Credential, ulong, Script, ICborType)"/>.</summary>
    public TxBuilder AddDeregisterStake(Credential credential, Script script, ICborType redeemer)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        _certificateDirectives.Add(new CertificateDirective(StakeDeregistration.Create(credential), script, ToPlutusData(redeemer)));
        return this;
    }

    /// <summary>Deregister a stake credential and state the deposit it paid.</summary>
    public TxBuilder AddDeregisterStake(Credential credential, ulong deposit)
    {
        _certificateDirectives.Add(new CertificateDirective(UnRegCert.Create(credential, deposit)));
        return this;
    }

    /// <summary>Deregister a stake credential with a stated deposit and a script witness.</summary>
    public TxBuilder AddDeregisterStake(Credential credential, ulong deposit, Script script, ICborType redeemer)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        _certificateDirectives.Add(new CertificateDirective(UnRegCert.Create(credential, deposit), script, ToPlutusData(redeemer)));
        return this;
    }

    /// <summary>Register a pool.</summary>
    public TxBuilder AddRegisterPool(PoolRegistration poolParams)
    {
        _certificateDirectives.Add(new CertificateDirective(poolParams));
        return this;
    }

    /// <summary>Update a pool that is already registered, without paying a deposit.</summary>
    public TxBuilder AddUpdatePool(PoolRegistration poolParams)
    {
        _registeredPools ??= [];
        _ = _registeredPools.Add(poolParams.Operator);
        return AddRegisterPool(poolParams);
    }

    // The pools a template updates (CertificateOptions.UpdatesRegisteredPool): the balance takes no deposit for their registrations, as for AddUpdatePool.
    internal void AddRegisteredPools(IEnumerable<PoolId> pools) => (_registeredPools ??= []).UnionWith(pools);

    /// <summary>Retire a pool at a given epoch.</summary>
    public TxBuilder AddRetirePool(PoolId pool, ulong epoch)
    {
        _certificateDirectives.Add(new CertificateDirective(PoolRetirement.Create(pool, epoch)));
        return this;
    }

    /// <summary>Adds any certificate. A pool registration pays the deposit as <see cref="AddRegisterPool"/> does; <see cref="AddUpdatePool"/> stays the route for a pool that is already registered.</summary>
    public TxBuilder AddCertificate(Certificate certificate)
    {
        _certificateDirectives.Add(new CertificateDirective(certificate));
        return this;
    }

    /// <summary>Adds any certificate with a script witness. A pool registration pays the deposit as <see cref="AddRegisterPool"/> does; <see cref="AddUpdatePool"/> stays the route for a pool that is already registered.</summary>
    public TxBuilder AddCertificate(Certificate certificate, Script script, ICborType redeemer)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        _certificateDirectives.Add(new CertificateDirective(certificate, script, ToPlutusData(redeemer)));
        return this;
    }

    /// <summary>Withdraw staking rewards.</summary>
    public TxBuilder AddWithdrawal(string rewardAddressHex, ulong amount)
    {
        _withdrawalDirectives.Add(new WithdrawalDirective(rewardAddressHex, amount));
        return this;
    }

    /// <summary>Withdraw staking rewards with script witness.</summary>
    public TxBuilder AddWithdrawal(string rewardAddressHex, ulong amount, Script script, ICborType redeemer)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        _withdrawalDirectives.Add(new WithdrawalDirective(rewardAddressHex, amount, script, ToPlutusData(redeemer)));
        return this;
    }

    /// <summary>Withdraw staking rewards with a reference script.</summary>
    public TxBuilder AddWithdrawal(string rewardAddressHex, ulong amount, ScriptHash scriptHash, ICborType redeemer)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        _withdrawalDirectives.Add(new WithdrawalDirective(rewardAddressHex, amount, null, ToPlutusData(redeemer)) { ScriptRefHash = scriptHash });
        return this;
    }

    /// <summary>Register a delegate representative; the anchor, when given, points to the DRep's published metadata.</summary>
    public TxBuilder AddRegisterDRep(Credential drep, ulong deposit, Anchor? anchor = null)
    {
        _certificateDirectives.Add(new CertificateDirective(RegDrepCert.Create(drep, deposit, anchor)));
        return this;
    }

    /// <summary>Unregister a delegate representative.</summary>
    public TxBuilder AddUnregisterDRep(Credential drep, ulong refund)
    {
        _certificateDirectives.Add(new CertificateDirective(UnRegDrepCert.Create(drep, refund)));
        return this;
    }

    /// <summary>Update a delegate representative: the DRep's anchor becomes the one given, so without an anchor the DRep's published metadata is removed.</summary>
    public TxBuilder AddUpdateDRep(Credential drep, Anchor? anchor = null)
    {
        _certificateDirectives.Add(new CertificateDirective(UpdateDrepCert.Create(drep, anchor)));
        return this;
    }

    /// <summary>Delegate voting power to a DRep.</summary>
    public TxBuilder AddVoteDelegation(Credential delegator, DRep drep)
    {
        _certificateDirectives.Add(new CertificateDirective(VoteDelegCert.Create(delegator, drep)));
        return this;
    }

    /// <summary>Delegate voting power to a DRep with script witness.</summary>
    public TxBuilder AddVoteDelegation(Credential delegator, DRep drep, Script script, ICborType redeemer)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        _certificateDirectives.Add(new CertificateDirective(VoteDelegCert.Create(delegator, drep), script, ToPlutusData(redeemer)));
        return this;
    }

    /// <summary>Set voting procedures.</summary>
    public TxBuilder SetVotingProcedures(VotingProcedures votingProcedures)
    {
        _votingProcedures = votingProcedures;
        return this;
    }

    /// <summary>Add a governance proposal.</summary>
    public TxBuilder AddProposal(ProposalProcedure proposal)
    {
        _proposals.Add(proposal);
        return this;
    }

    /// <summary>Set the change address. <c>CompleteAsync</c> needs it unless <see cref="From(string)"/> named an address to spend from.</summary>
    public TxBuilder SetChangeAddress(string bech32Address)
    {
        _changeAddress = bech32Address;
        return this;
    }

    /// <summary>Spend from this address: <c>CompleteAsync</c> fetches its UTxOs once for the coin-selection pool and the collateral pool, and pays change there unless <see cref="SetChangeAddress(string)"/> was called.</summary>
    public TxBuilder From(string bech32Address)
    {
        ArgumentNullException.ThrowIfNull(bech32Address);
        _fromAddress = bech32Address;
        return this;
    }

    /// <summary>Spend from this address, as <see cref="From(string)"/> does.</summary>
    public TxBuilder From(Wallet.Models.Addresses.Address address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return From(address.ToBech32());
    }

    /// <summary>Set validity start slot.</summary>
    public TxBuilder SetValidFrom(ulong slot)
    {
        _validFrom = slot;
        return this;
    }

    /// <summary>Set validity end slot (TTL).</summary>
    public TxBuilder SetValidTo(ulong slot)
    {
        _validUntil = slot;
        return this;
    }

    /// <summary>Set the network ID.</summary>
    public TxBuilder SetNetworkId(int networkId)
    {
        _networkId = networkId;
        return this;
    }

    /// <summary>Set the era whose form the transaction is written in, as <see cref="TransactionBuilder.SetEra"/> does: Conway, the default, or Dijkstra. A draft keeps its own era unless this is called.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The era is another one.</exception>
    public TxBuilder SetEra(Era era)
    {
        _era = TransactionBuilder.Written(era);
        return this;
    }

    /// <summary>Add a required signer.</summary>
    public TxBuilder AddRequiredSigner(KeyHash signer)
    {
        _requiredSigners.Add(signer);
        return this;
    }

    /// <summary>Add a metadata entry.</summary>
    public TxBuilder AddMetadata(ulong label, TransactionMetadatum value)
    {
        _metadata[label] = value;
        return this;
    }

    /// <summary>Provide a script explicitly (for witness set).</summary>
    public TxBuilder ProvideScript(Script script)
    {
        _providedScripts.Add(script);
        return this;
    }

    /// <summary>Provide a datum for the witness set that no spent input asks for: the ledger takes it only when an output of the transaction, or of a reference input, names its hash.</summary>
    public TxBuilder ProvideDatum(PlutusData datum)
    {
        _providedDatums.Add(datum);
        return this;
    }

    /// <summary>Provide specific UTxOs for collateral (optional, auto-selected if not provided).</summary>
    /// <remarks>Give the collateral yourself when an input you name belongs to someone else: without it, an input that a key locks can serve as collateral when the other UTxOs do not suffice.</remarks>
    public TxBuilder ProvideCollateral(IEnumerable<ResolvedInput> utxos)
    {
        ArgumentNullException.ThrowIfNull(utxos);
        _collateralPool = [.. utxos];
        return this;
    }

    /// <summary>Set the coin selection strategy.</summary>
    public TxBuilder UseCoinSelector(CoinSelectionStrategy strategy)
    {
        _coinSelectionStrategy = strategy;
        return this;
    }

    /// <summary>Set the treasury value.</summary>
    public TxBuilder SetTreasuryValue(ulong treasuryValue)
    {
        _treasuryValue = treasuryValue;
        return this;
    }

    /// <summary>Set the donation amount.</summary>
    public TxBuilder SetDonation(ulong donation)
    {
        _donation = donation;
        return this;
    }

    /// <summary>Add fee padding (added to every fee calculation).</summary>
    public TxBuilder SetFeePadding(ulong padding)
    {
        _feePadding = padding;
        return this;
    }

    /// <summary>Set a minimum fee floor.</summary>
    public TxBuilder SetMinimumFee(ulong minFee)
    {
        _minimumFee = minFee;
        return this;
    }

    /// <summary>Use an external script evaluator instead of the built-in Plutus VM. It gets the draft transaction, its resolved inputs and the token of <see cref="CompleteAsync(CancellationToken)"/>. It is asked first on a body without change, where its failure is passed over, and then on the balanced transaction, where it stands.</summary>
    public TxBuilder UseEvaluator(
        Func<Transaction, IReadOnlyList<ResolvedInput>, CancellationToken, Task<IReadOnlyList<Plutus.VM.Models.EvaluationResult>>> evaluator)
    {
        _evaluator = evaluator;
        return this;
    }

    /// <summary>
    /// Completes the transaction: resolves UTxOs, performs coin selection,
    /// calculates fees, builds change output, selects collateral, evaluates scripts.
    /// Returns a balanced, ready-to-sign transaction.
    /// Each call reads the protocol parameters from the provider once and keeps none of them for the next call.
    /// If what is left over is ADA alone, too little for a change output on top of the fee, and no further UTxO can be added, the change output is left out and all of it is paid as fee.
    /// If no choice of collateral leaves a return over its minimum, collateral of ADA alone is taken whole as the total collateral, with no return: the coin beyond the required collateral is at stake only if a script fails.
    /// A change with more tokens than one output may hold (the protocol's maximum value size) is split over several outputs at the change address, each with at least its minimum coin.
    /// </summary>
    /// <param name="cancellationToken">Cancels the provider calls the completion makes; an external evaluator gets it too.</param>
    /// <exception cref="SlotConversionException">A script runs on a transaction with a validity bound and the provider has no <see cref="SlotNetworkConfig"/> for its network, or the bound is outside it.</exception>
    /// <exception cref="InvalidOperationException">A vote or proposal needs a Plutus script that was given to the builder or that a spent or reference input holds: TxBuilder cannot give its redeemer. A native script there is not refused, nor a script that nobody gives.</exception>
    public Task<Transaction> CompleteAsync(CancellationToken cancellationToken = default) =>
        CompleteAsync(new TransactionBuilder(), cancellationToken);

    private static InvalidOperationException DraftTakenError() =>
        new("The draft was taken by an earlier CompleteAsync, which writes into it even when it fails or is cancelled; make a new draft.");

    /// <summary>
    /// Completes a transaction that starts from a draft made on the low-level <see cref="TransactionBuilder"/>: the draft's inputs, reference inputs, outputs, mint, certificates, withdrawals, scripts, datums and metadata are kept, this builder's own intents are added on top, and selection, fee, change, collateral and script evaluation run as in <see cref="CompleteAsync(CancellationToken)"/>.
    /// The completion writes into the draft object itself and takes the draft before its first write: a taken draft is refused with <see cref="InvalidOperationException"/>, also when the call that took it failed or was cancelled, so a retry starts from a new draft. A call that refuses the draft, or fails one of its checks, does not take it; any call that has passed the checks takes the draft before its first await, so of two calls at once on one draft only one goes on.
    /// A draft input is resolved from this builder's own UTxOs or else fetched once from the provider; one the provider does not know is refused.
    /// The draft's change mark, fee, collateral total and collateral return are replaced; its collateral inputs become the collateral pool. The draft's protocol parameters, when set, price the whole call.
    /// </summary>
    /// <param name="draft">The draft to complete. It may not carry a signature, may not have its redeemers set by index, may not name an input or reference input that this builder names too, and sets collateral only when a script runs.</param>
    /// <param name="cancellationToken">Cancels the provider calls the completion makes; an external evaluator gets it too.</param>
    /// <exception cref="SlotConversionException">A script runs on a transaction with a validity bound and the provider has no <see cref="SlotNetworkConfig"/> for its network, or the bound is outside it.</exception>
    /// <exception cref="InvalidOperationException">A vote or proposal needs a Plutus script that was given to the builder or that a spent or reference input holds: TxBuilder cannot give its redeemer. A native script there is not refused, nor a script that nobody gives.</exception>
    public async Task<Transaction> CompleteAsync(TransactionBuilder draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.DraftTaken)
        {
            throw DraftTakenError();
        }

        string changeAddress = _changeAddress ?? _fromAddress ?? throw new InvalidOperationException("Change address is required. Call SetChangeAddress() or From() before CompleteAsync().");

        draft.RejectSignatures("The draft carries a signature; sign the transaction that CompleteAsync returns.");
        RejectShared(draft.Inputs, [.. _explicitInputs.Select(input => input.Utxo.Outref)]);
        RejectShared(draft.ReferenceInputs, [.. _referenceInputs.Select(input => input.Outref)]);
        if (draft.RedeemersSetByIndex)
        {
            throw new InvalidOperationException("Set the draft's redeemers by target (AddInput with an InputBuilderResult, or AddMint, AddCertificate, AddWithdrawal with a script); index-keyed redeemers cannot survive coin selection.");
        }

        bool runsScript = draft.Redeemers is { } || draft.RedeemerSet.HasRedeemers || _explicitInputs.Any(input => input.Redeemer is { }) || _mintDirectives.Any(mint => mint.Redeemer is { })
            || _certificateDirectives.Any(cert => cert.Redeemer is { }) || _withdrawalDirectives.Any(wd => wd.Redeemer is { });
        if (!runsScript && (draft.CollateralInputs is { Count: > 0 } || draft.TotalCollateral is { } || draft.CollateralReturn is { }))
        {
            throw new InvalidOperationException("The draft sets collateral but runs no script.");
        }

        // The draft is taken here, in one step with its check and before the first await: of two calls on one draft only one goes on, since a second completion would add every intent again.
        if (!draft.TakeDraft())
        {
            throw DraftTakenError();
        }

        ProtocolParams pparams = draft.ProtocolParams ?? await _provider.GetParametersAsync(cancellationToken).ConfigureAwait(false);
        TransactionBuilder builder = draft;
        builder.ProtocolParams = pparams;
        builder.ChangeOutputIndex = null;
        List<ResolvedInput> draftInputs = await ResolveDraft(builder.Inputs, cancellationToken).ConfigureAwait(false);
        List<ResolvedInput> draftReferences = await ResolveDraft(builder.ReferenceInputs, cancellationToken).ConfigureAwait(false);
        List<ResolvedInput> draftCollateral = await ResolveDraft(builder.CollateralInputs, cancellationToken).ConfigureAwait(false);
        _ = builder.ClearCollateral().ClearCollateralReturn();

        if (_validUntil is not null)
        {
            _ = builder.SetValidTo(_validUntil.Value);
        }

        if (_validFrom is not null)
        {
            _ = builder.SetValidFrom(_validFrom.Value);
        }

        if (_networkId is not null)
        {
            _ = builder.SetNetworkId(_networkId.Value);
        }

        if (_era is not null)
        {
            _ = builder.SetEra(_era.Value);
        }

        if (_votingProcedures is not null)
        {
            _ = builder.SetVotingProcedures(_votingProcedures);
        }

        if (_treasuryValue is not null)
        {
            _ = builder.SetTreasuryValue(_treasuryValue.Value);
        }

        if (_donation is not null)
        {
            _ = builder.SetDonation(_donation.Value);
        }

        foreach (KeyHash signer in _requiredSigners)
        {
            _ = builder.AddRequiredSigner(signer);
        }

        foreach (ProposalProcedure proposal in _proposals)
        {
            _ = builder.AddProposalProcedure(proposal);
        }

        foreach (PlutusData datum in _providedDatums)
        {
            _ = builder.AddPlutusData(datum);
        }

        foreach (KeyValuePair<ulong, TransactionMetadatum> kv in _metadata)
        {
            _ = builder.AddMetadata(kv.Key, kv.Value);
        }

        // Must be set before fee calculation.
        if (builder.BuildAuxiliaryData() is { })
        {
            _ = builder.ComputeAndSetAuxDataHash();
        }

        foreach (ResolvedInput refInput in _referenceInputs)
        {
            _ = builder.AddReferenceInput(refInput.Outref);
        }

        List<ResolvedInput> spending = [.. _explicitInputs.Select(input => input.Utxo), .. draftInputs];
        List<ResolvedInput> referenceInputs = [.. _referenceInputs, .. draftReferences];

        foreach (InputDirective input in _explicitInputs)
        {
            if (input.Redeemer is { } redeemer)
            {
                (Script script, bool isReference) = ResolveScriptForInput(input.Utxo, [.. spending, .. referenceInputs]);

                InputBuilderResult result;
                if (isReference)
                {
                    // Script is a reference script, held by a spent or reference input — don't add to witness set
                    result = new InputBuilder(input.Utxo.Outref, input.Utxo.Output)
                        .PlutusScriptRef(script.Hash(), redeemer, input.Datum);
                }
                else if (input.Datum is { } datum)
                {
                    result = new InputBuilder(input.Utxo.Outref, input.Utxo.Output)
                        .PlutusScript(script, redeemer, datum);
                }
                else
                {
                    result = new InputBuilder(input.Utxo.Outref, input.Utxo.Output)
                        .PlutusScriptInlineDatum(script, redeemer);
                }

                _ = builder.AddInput(result);
            }
            else
            {
                _ = builder.AddInput(input.Utxo.Outref);
            }
        }

        foreach (MintDirective mint in _mintDirectives)
        {
            MultiAssetMint mintValue = BuildMintValue(mint);

            if (mint.Script is { } mintScript && mint.Redeemer is { } redeemer)
            {
                _ = builder.AddMint(mintValue, mintScript, redeemer);
            }
            else if (mint.NativeScript is { } nativeScript)
            {
                _ = builder.AddNativeScript(nativeScript);
                _ = builder.AddMint(mintValue);
            }
            else
            {
                _ = builder.AddMint(mintValue);
            }
        }

        foreach (CertificateDirective cert in _certificateDirectives)
        {
            if (cert.Script is { } certScript && cert.Redeemer is { } redeemer)
            {
                _ = builder.AddCertificate(cert.Certificate, certScript, redeemer);
            }
            else
            {
                _ = builder.AddCertificate(cert.Certificate);
            }
        }

        foreach (WithdrawalDirective wd in _withdrawalDirectives)
        {
            if (wd.Script is { } withdrawalScript && wd.Redeemer is { } redeemer)
            {
                _ = builder.AddWithdrawal(wd.RewardAddressHex, wd.Amount, withdrawalScript, redeemer);
            }
            else
            {
                _ = builder.AddWithdrawal(wd.RewardAddressHex, wd.Amount);
            }
        }

        foreach (OutputDirective output in _outputDirectives)
        {
            if (output.Burn)
            {
                // The burn address is an enterprise address with an all-zero key hash, on the change address's network.
                output.AddressBytes = [(byte)(0x60 | (Wallet.Models.Addresses.Address.FromBech32(changeAddress).BytesNoCopy[0] & 0x0F)), .. new byte[28]];
            }

            TransactionOutput built = BuildOutput(output, pparams);
            _ = builder.AddOutput(built);
        }

        // An output given raw or on a draft keeps its coin as given: one under its minimum is refused here, as the node would refuse it.
        foreach ((int index, TransactionOutput output) in builder.Outputs.Index())
        {
            if (FeeEngine.MinLovelace(output, pparams.AdaPerUTxOByte ?? 0) is var minimum && output.Amount.Lovelace < minimum)
            {
                throw new InvalidOperationException($"Output {index} holds {output.Amount.Lovelace} lovelace, under its minimum of {minimum}.");
            }
        }

        builder.IntegrateWithdrawals();
        List<ResolvedInput> fetched = _fromAddress is { } fromAddress
            ? await _provider.GetUtxosAsync([fromAddress], cancellationToken).ConfigureAwait(false)
            : [];
        List<ResolvedInput> pool = DistinctInputs(_unspentOutputs.Concat(fetched).Where(candidate => !spending.Any(input => InputComparer.Compare(input.Outref, candidate.Outref) == 0)
            && !referenceInputs.Any(input => InputComparer.Compare(input.Outref, candidate.Outref) == 0)));
        List<Script> scripts = PlaceScripts(builder, [.. spending, .. referenceInputs], []);
        ReindexRedeemers(builder, null);
        ThrowFirst(TransactionValidator.Structure(builder, () => RunsPlutusV3(builder, scripts, [.. spending, .. referenceInputs]), Network, changeAddress));
        _ = builder.SetFee(300_000);
        if (builder.Redeemers is { })
        {
            Transaction unfinished = builder.BuildInEra();
            try
            {
                _ = await EvaluateScripts(builder, unfinished, DistinctInputs(spending.Concat(referenceInputs)), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (_evaluator is null
                ? error.InnerException is not null && error.GetType() == typeof(InvalidOperationException)
                : error is not OperationCanceledException)
            {
                // This run measures a body with a placeholder fee and no change output yet, where a script may fail that passes on the balanced
                // transaction: that failure is no answer. The built-in evaluator reports it as a plain InvalidOperationException around the script's
                // own error (ScriptContextBuilder.EvaluateTx); a provider's failure and a SlotConversionException are not the script's, and come out here.
                // An outside evaluator cannot say whether a script failed or its service did, so whatever it throws but a cancellation is passed over:
                // either comes again when Balance asks it on the balanced transaction, where it stops the build with its own error.
                // The placeholder units stay, and the run on the balanced transaction in Balance decides.
            }
        }
        List<ResolvedInput> collateralPool = draftCollateral.Count > 0 ? draftCollateral : _collateralPool ?? [.. pool];
        // Collateral that the caller gave stands as given; else the inputs he named may serve as collateral too, once the pool alone does not suffice.
        List<ResolvedInput> namedInputs = draftCollateral.Count > 0 || _collateralPool is not null ? [] : [.. spending];
        return await Balance(builder, changeAddress, spending, referenceInputs, collateralPool, namedInputs, scripts, pool, inPlace: true, evaluate: true, cancellationToken: cancellationToken)
            .ConfigureAwait(false) ?? throw new InvalidOperationException("Fee structure did not settle.");
    }

    // An input that the draft and this builder both name would stand in the body twice.
    private static void RejectShared(IReadOnlyList<TransactionInput>? drafted, List<TransactionInput> own)
    {
        foreach (TransactionInput input in drafted ?? [])
        {
            if (own.Exists(other => InputComparer.Compare(other, input) == 0))
            {
                throw new InvalidOperationException($"The draft and the builder both name {input.TransactionId}#{input.Index}; name it once.");
            }
        }
    }

    private async Task<List<ResolvedInput>> ResolveDraft(IReadOnlyList<TransactionInput>? references, CancellationToken cancellationToken)
    {
        List<ResolvedInput> resolved = [];
        List<ResolvedInput> known = [.. _explicitInputs.Select(input => input.Utxo), .. _unspentOutputs, .. _referenceInputs];
        foreach (TransactionInput reference in references ?? [])
        {
            int at = known.FindIndex(candidate => InputComparer.Compare(candidate.Outref, reference) == 0);
            resolved.Add(at >= 0
                ? known[at]
                : await _provider.GetUtxoByOutRefAsync(reference.TransactionId, reference.Index, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"The draft names {reference.TransactionId}#{reference.Index}, which the provider does not know."));
        }
        return resolved;
    }

    private static List<Script> CollectScripts(TransactionBuilder builder, IEnumerable<ResolvedInput> inputs)
    {
        List<Script> scripts = [.. builder.PlutusScripts];
        foreach (ResolvedInput input in inputs)
        {
            if (input.Output is PostAlonzoTransactionOutput { ScriptRef: { } reference } && reference.Deserialize<Script>() is var script && script.Version() > 0)
            {
                scripts.Add(script);
            }
        }
        return scripts;
    }

    // The ledger takes a script from the witness set or from a spent or reference input, and refuses one in the witness set that such an input holds
    // (Babbage Utxow, babbageMissingScripts): a script that an input holds leaves the witness set, also when coin selection spends that input later, and
    // a provided script that the body needs and nothing holds goes in. The script data hash takes from the list returned here the scripts that the body needs.
    private List<Script> PlaceScripts(TransactionBuilder builder, List<ResolvedInput> holders, List<ResolvedInput> collateral)
    {
        builder.DropScripts(Held);
        HashSet<ScriptHash> needed = WitnessRequirements.FromBuilder(builder, [.. holders, .. collateral]).ScriptHashes;
        HashSet<ScriptHash> written = [.. builder.PlutusScripts.Select(script => script.Hash()), .. (builder.NativeScripts ?? []).Select(script => script.Hash())];
        foreach (Script script in _providedScripts)
        {
            ScriptHash hash = script.Hash();
            if (needed.Contains(hash) && !Held(hash) && written.Add(hash))
            {
                _ = script is MultiSigScript native ? builder.AddNativeScript(native.NativeScript) : builder.AddPlutusScript(script);
            }
        }
        List<Script> scripts = CollectScripts(builder, holders);
        // No road of TxBuilder gives a vote or a proposal its redeemer: a Plutus script that a script voter or a proposal's policy needs is refused here, not by the node.
        IEnumerable<ScriptHash> unredeemed = (builder.Votes?.Value.Keys.AsEnumerable() ?? []).Where(voter => voter.Tag is 1 or 3).Select(voter => new ScriptHash(voter.Hash.AsSpan()))
            .Concat((builder.ProposalProcedures?.AsEnumerable() ?? []).Select(proposal => proposal.GovAction.PolicyHash).OfType<ScriptHash>());
        if (scripts.Select(script => script.Hash()).Intersect(unredeemed).ToArray() is [ScriptHash unanswered, ..])
        {
            throw new InvalidOperationException($"A vote or proposal needs Plutus script {unanswered}, whose redeemer TxBuilder cannot give; build the transaction on TransactionBuilder with SetRedeemers.");
        }
        return scripts;

        bool Held(ScriptHash hash) => ResolveScriptFromOutputs(holders, hash) is { };
    }

    internal async Task<Transaction?> Finalize(
        TransactionBuilder builder, string changeAddress, List<ResolvedInput> resolvedInputs, List<ResolvedInput> allUtxos,
        List<ResolvedInput> collateralPool, List<ResolvedInput> spare, bool evaluate = true, CancellationToken cancellationToken = default)
    {
        builder.RejectSignatures();
        builder.IntegrateWithdrawals();
        builder.IntegrateRedeemerSet();
        List<Script> scripts = builder.Redeemers is { }
            ? CollectScripts(builder, resolvedInputs.Concat((builder.ReferenceInputs ?? []).Select(reference => TransactionBuilderExtensions.Resolve(reference, allUtxos))))
            : [];
        ThrowFirst(TransactionValidator.Structure(builder, () => RunsPlutusV3(builder, scripts, [.. resolvedInputs, .. allUtxos, .. collateralPool]), Network, changeAddress));
        // The spent inputs are offered as collateral only when the builder names none: collateral that a pre-build hook names and that falls short is replaced from the pool alone.
        return await Balance(builder, changeAddress, resolvedInputs, allUtxos, collateralPool, builder.CollateralInputs is null ? [.. resolvedInputs] : [], scripts, spare, inPlace: false, evaluate, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Transaction?> Balance(TransactionBuilder builder, string changeAddress,
        List<ResolvedInput> spending, List<ResolvedInput> allUtxos, List<ResolvedInput> collateralPool, List<ResolvedInput> namedInputs,
        List<Script> scripts, List<ResolvedInput> pool, bool inPlace, bool evaluate, CancellationToken cancellationToken)
    {
        EarlierFee = LaterFee = null;
        // Units that no run has measured are the limit of a whole transaction, which would ask that fee and collateral of each redeemer: they count as nothing
        // until the run on the balanced transaction measures them. Of a target that a list names twice, the last entry is the one the ledger reads.
        // Without a run, each unmeasured redeemer (no units, or the placeholder) carries the placeholder, for the caller to replace.
        if (builder.Redeemers is { })
        {
            _ = TransactionBuilderExtensions.UpdateRedeemersWithEvalResults(builder, [.. TransactionBuilderExtensions.RedeemerUnits(builder.Redeemers)
                .GroupBy(unit => (unit.Tag, unit.Index), (_, same) => same.Last())
                .Select(unit => new Plutus.VM.Models.EvaluationResult(unit.Tag, unit.Index,
                    (unit.Mem, unit.Steps) != (0, 0) && (unit.Mem, unit.Steps) != (PlaceholderExUnits.Mem, PlaceholderExUnits.Steps) ? new(unit.Mem, unit.Steps)
                    : evaluate ? new(0, 0) : new(PlaceholderExUnits.Mem, PlaceholderExUnits.Steps)))]);
        }
        int structureLimit = pool.Count + collateralPool.Count + namedInputs.Count + 2;
        int repairs = 0;
        bool rebuild = false;
        List<(int Tag, ulong Index, ulong Mem, ulong Steps)[]> seen = [];
        (ulong budget, OutputValue? deficit) = TransactionBuilderExtensions.BuildChangeOutput(builder, spending, changeAddress, _registeredPools);
        // CompleteAsync ran the scripts before this; a template's redeemers hold no measured units until the run below, and without evaluation no run changes them.
        bool measured = inPlace || !evaluate;
        if (builder.Redeemers is { } && builder.CollateralInputs is null
            && !TransactionBuilderExtensions.TrySelectCollateral(builder, 0, collateralPool, namedInputs))
        {
            throw new InvalidOperationException("Insufficient collateral funds.");
        }
        SetIntegrityHash();
        while (!rebuild && repairs <= structureLimit)
        {
            if (deficit is { } || builder.Inputs.Count == 0)
            {
                if (!AddSpending(deficit ?? Lovelace.Create(0), orLargest: !deficit.HasValue))
                {
                    throw TransactionBuilderExtensions.InsufficientSpending(TransactionBuilderExtensions.Uncovered(deficit, pool), Counts());
                }
                seen.Clear();
                repairs++;
                continue;
            }

            List<ResolvedInput> prices = [.. spending, .. allUtxos, .. collateralPool];
            FeeInputs inputs = new(Budget: budget, Padding: _feePadding, MinimumFee: _minimumFee ?? 0);
            FeeResult fee = TransactionBuilderExtensions.PriceStructure(builder, prices, inputs, 0, out Transaction result);
            if (fee.Status != FeeStatus.Balanced)
            {
                (EarlierFee, LaterFee) = (LaterFee, fee.FeeHint);
                TransactionBuilderExtensions.RejectFixedFee(fee);
                bool changed = fee.Status.HasFlag(FeeStatus.SpendingShort) &&
                    (AddSpending(Lovelace.Create(fee.SpendingRequest), orLargest: true) || TransactionBuilderExtensions.TryDropChange(builder));
                if (!rebuild && fee.Status.HasFlag(FeeStatus.CollateralShort))
                {
                    // A round that repaired the spending asked at the fee of the body before it: the named inputs wait for a round short of collateral alone.
                    changed |= TransactionBuilderExtensions.TrySelectCollateral(builder, fee.FeeHint, collateralPool, changed ? null : namedInputs);
                }
                if (!changed)
                {
                    // More funds would not mend measured units over the maximum, whose fee asks the collateral or spending that falls short: the error names the units.
                    ThrowFirst(TransactionValidator.Sizes(builder, fee.LedgerSize).Where(finding => measured && finding.Rule == TransactionRule.ExecutionUnitsTooLarge));
                    throw TransactionBuilderExtensions.InsufficientFunds(fee, Counts());
                }
                seen.Clear();
                repairs++;
                continue;
            }

            if (!evaluate || builder.Redeemers is not { } present)
            {
                return Sized(result, fee.LedgerSize);
            }
            seen.Add(UnitVector(present));
            if (!await EvaluateScripts(builder, result, DistinctInputs(spending.Concat(allUtxos)), cancellationToken).ConfigureAwait(false))
            {
                return Sized(result, fee.LedgerSize);
            }
            measured = true;
            (int, ulong, ulong, ulong)[] next = UnitVector(builder.Redeemers!.Value);
            if (seen.Count == 4 || seen.Any(previous => previous.AsSpan().SequenceEqual(next)))
            {
                throw new InvalidOperationException("script units did not settle");
            }
            SetIntegrityHash();
        }
        return rebuild ? null : throw TransactionBuilderExtensions.DidNotSettle(EarlierFee, LaterFee);

        void SetIntegrityHash()
        {
            if (TransactionBuilderExtensions.HasScriptData(builder, scripts))
            {
                HashSet<ScriptHash> needed = WitnessRequirements.FromBuilder(builder, [.. spending, .. allUtxos, .. collateralPool]).ScriptHashes;
                _ = builder.ComputeAndSetScriptDataHash([.. scripts.Where(script => needed.Contains(script.Hash()))]);
            }
        }

        Transaction Sized(Transaction transaction, ulong ledgerSize)
        {
            ThrowFirst(TransactionValidator.Sizes(builder, ledgerSize));
            return transaction;
        }

        string Counts() => $"from {TransactionBuilderExtensions.Counted(spending.Count + pool.Count, "UTxO")}";

        bool AddSpending(OutputValue request, bool orLargest)
        {
            if (pool.Count == 0)
            {
                return false;
            }
            // Collateral can overlap spending under the ledger rules, but first use any other candidates, and a UTxO that carries a script last: spending it takes the script off the chain.
            // An input takes at least 36 bytes of the body, so one selection takes no more inputs than the maximum transaction size holds.
            List<ResolvedInput> scriptless = [.. pool.Where(candidate => candidate.Output is not PostAlonzoTransactionOutput { ScriptRef: { } })];
            List<ResolvedInput> remaining = [.. scriptless.Where(candidate => !(builder.CollateralInputs ?? []).Any(input => InputComparer.Compare(input, candidate.Outref) == 0))];
            int limit = builder.ProtocolParams?.MaxTransactionSize is { } size ? int.CreateSaturating(size / 36) : int.MaxValue;
            List<ResolvedInput> selected = Choose(remaining, request, orLargest, _coinSelectionStrategy, limit);
            if (selected.Count == 0 && remaining.Count < scriptless.Count)
            {
                selected = Choose(scriptless, request, orLargest, _coinSelectionStrategy, limit);
            }
            if (selected.Count == 0 && scriptless.Count < pool.Count)
            {
                selected = Choose(pool, request, orLargest, _coinSelectionStrategy, limit);
            }
            // Only more inputs than the size holds may cover the need: they are selected, and the size check refuses the transaction with its size.
            if (selected.Count == 0 && limit < pool.Count)
            {
                selected = Choose(pool, request, orLargest, _coinSelectionStrategy);
            }
            if (selected.Count == 0)
            {
                return false;
            }
            List<TransactionInput> previous = inPlace ? [.. builder.Inputs.Order(InputComparer)] : [];
            foreach (ResolvedInput input in selected)
            {
                if (inPlace)
                {
                    _ = builder.AddInput(input.Outref);
                }
                spending.Add(input);
                _ = pool.Remove(input);
            }
            if (!inPlace)
            {
                rebuild = true;
                return true;
            }
            if (builder.Redeemers is { })
            {
                ReindexRedeemers(builder, previous);
            }
            // Only CompleteAsync's road comes here, where allUtxos are the reference inputs: the inputs just selected may hold a script or need one.
            scripts = PlaceScripts(builder, [.. spending, .. allUtxos], collateralPool);
            SetIntegrityHash();
            (budget, deficit) = TransactionBuilderExtensions.BuildChangeOutput(builder, spending, changeAddress, _registeredPools);
            return true;
        }
    }

    internal static List<ResolvedInput> Choose(List<ResolvedInput> candidates, OutputValue request, bool orLargest,
        CoinSelectionStrategy strategy = CoinSelectionStrategy.LargestFirst, int maxInputs = int.MaxValue)
    {
        List<ResolvedInput> selected;
        try
        {
            selected = CoinSelectionUtil.Select(candidates, [request], strategy, maxInputs).Inputs;
        }
        catch (InvalidOperationException)
        {
            selected = [];
        }
        return selected.Count == 0 && orLargest && candidates.Count > 0
            ? [candidates.MaxBy(input => input.Output.Amount.Lovelace)!]
            : selected;
    }

    private static (int Tag, ulong Index, ulong Mem, ulong Steps)[] UnitVector(Redeemers redeemers) =>
        [.. TransactionBuilderExtensions.RedeemerUnits(redeemers).Order()];

    private static void ThrowFirst(IEnumerable<TransactionRuleException> findings)
    {
        if (findings.FirstOrDefault() is { } finding)
        {
            throw finding;
        }
    }

    // Whether a Plutus V3 or later script is needed and supplied, by the filter of SetIntegrityHash: the V3 and V4 contexts refuse an input that is also a reference input.
    private static bool RunsPlutusV3(TransactionBuilder builder, List<Script> scripts, List<ResolvedInput> resolutions)
    {
        if (builder.Redeemers is not { })
        {
            return false;
        }
        HashSet<ScriptHash> needed = WitnessRequirements.FromBuilder(builder, resolutions).ScriptHashes;
        return scripts.Any(script => script.Version() >= 3 && needed.Contains(script.Hash()));
    }

    internal static IComparer<TransactionInput> InputComparer { get; } = Comparer<TransactionInput>.Create(static (a, b) =>
    {
        int order = a.TransactionId.CompareTo(b.TransactionId);
        return order == 0 ? a.Index.CompareTo(b.Index) : order;
    });

    internal static List<ResolvedInput> DistinctInputs(IEnumerable<ResolvedInput> inputs)
    {
        SortedSet<TransactionInput> seen = [with(InputComparer)];
        List<ResolvedInput> result = [];
        foreach (ResolvedInput input in inputs)
        {
            if (seen.Add(input.Outref))
            {
                result.Add(input);
            }
        }
        return result;
    }

    internal static PlutusData ToPlutusData(ICborType value)
    {
        if (value is PlutusData plutusData)
        {
            return plutusData;
        }

        // Use Raw bytes if available (deserialized types have this populated)
        ReadOnlyMemory<byte> cbor = value.Raw.IsEmpty
            ? SerializeUsingRuntimeType(value)
            : value.Raw;
        return CborSerializer.Deserialize<PlutusData>(cbor);
    }

    private static byte[] SerializeUsingRuntimeType(ICborType value)
    {
        System.Reflection.MethodInfo serializeMethod = typeof(CborSerializer)
            .GetMethod(nameof(CborSerializer.Serialize))!
            .MakeGenericMethod(value.GetType());
        try
        {
            return (byte[])serializeMethod.Invoke(null, [value])!;
        }
        catch (System.Reflection.TargetInvocationException error) when (error.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error.InnerException);
            throw;
        }
    }

    private (Script Script, bool IsReference) ResolveScriptForInput(ResolvedInput utxo, List<ResolvedInput> holders)
    {
        ScriptHash scriptHash = new(ExtractScriptHash(utxo.Output));

        // 1. A spent or reference input holds the script: the ledger counts it as a reference script, so it stays out of the witness set
        if (ResolveScriptFromOutputs(holders, scriptHash) is { } referenced)
        {
            return (referenced, true);
        }

        // 2. Check provided scripts
        foreach (Script provided in _providedScripts)
        {
            if (provided.Hash() == scriptHash)
            {
                return (provided, false);
            }
        }

        throw new InvalidOperationException(
            $"Cannot resolve script for input {Convert.ToHexString(utxo.Outref.TransactionId.AsSpan())}#{utxo.Outref.Index}. " +
            "Provide the script via ProvideScript() or AddReferenceInput().");
    }

    /// <summary>
    /// Evaluates scripts using the external evaluator if provided, otherwise the built-in Plutus VM.
    /// </summary>
    private async Task<bool> EvaluateScripts(TransactionBuilder builder, Transaction transaction, List<ResolvedInput> resolvedInputs, CancellationToken cancellationToken)
    {
        IReadOnlyList<Plutus.VM.Models.EvaluationResult> evaluated;
        if (_evaluator is { } evaluator)
        {
            evaluated = await evaluator(transaction, resolvedInputs, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // The contexts of Plutus V1 to V3 are made from Conway's types, which read a plain Dijkstra body as it is, and from the builder's witnesses in the Conway form:
            // a Plutus V4 script there is refused, as the evaluator runs none. A body read from the transaction is a view; the evaluator reads many members, so index it once.
            ConwayTransactionBody body = ConwayTransactionBody.Read(transaction.Body.Raw);
            evaluated = ScriptContextBuilder.EvaluateTx(body, builder.BuildWitnessSet(), resolvedInputs,
                await SlotsFor(body, cancellationToken).ConfigureAwait(false), builder.ProtocolParams?.CostModelsForScriptLanguage, TransactionBuilderExtensions.EvaluatorVersion(builder.ProtocolParams),
                budget: TransactionBuilderExtensions.EvaluatorBudget(builder.ProtocolParams));
        }
        return TransactionBuilderExtensions.UpdateRedeemersWithEvalResults(builder, evaluated);
    }

    // The provider's SlotNetworkConfig, read once per builder, when the transaction has a validity bound.
    private async Task<SlotNetworkConfig?> SlotsFor(ConwayTransactionBody body, CancellationToken cancellationToken) =>
        body.ValidityIntervalStart is null && body.TimeToLive is null ? null : _slotConfig ??= await _provider.GetSlotNetworkConfigAsync(cancellationToken).ConfigureAwait(false);

    // Reuse the codec's ledger comparer even for newly created redeemer keys.
    internal static readonly IEqualityComparer<RedeemerKey> RedeemerKeyComparer = CborMap<RedeemerKey, RedeemerValue>.KeyComparer;

    // The units a redeemer carries until the evaluator prices it: the mainnet limit for one transaction.
    internal static readonly ExUnits PlaceholderExUnits = ExUnits.Create(14_000_000, 10_000_000_000);

    /// <summary>
    /// Each distinct key's place among the keys in the given order, by the key's hex in any case:
    /// the index a redeemer for that key points at (the ledger's indexOf on a body map or set).
    /// </summary>
    internal static Dictionary<string, int> RedeemerIndices<TKey>(IEnumerable<TKey> keys, IComparer<TKey> order, Func<TKey, string> hex)
    {
        Dictionary<string, int> indices = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (TKey key in keys.Order(order))
        {
            _ = indices.TryAdd(hex(key), indices.Count);
        }

        return indices;
    }

    /// <summary>
    /// Builds a complete redeemer map from the mint and withdrawal directives (the redeemers of the spend and certificate directives are already in the builder's RedeemerSet)
    /// and from the builder's own RedeemerSet, each by its target in the body as it stands: a directive wins over the set on a shared target.
    /// </summary>
    private void ReindexRedeemers(TransactionBuilder builder, List<TransactionInput>? previous)
    {
        List<TransactionInput> sorted = [.. builder.Inputs.Order(InputComparer)];
        RedeemerMap? old = builder.Redeemers is RedeemerMap map ? map : null;
        Dictionary<RedeemerKey, RedeemerValue> redeemerMap = [with(RedeemerKeyComparer)];
        RedeemerBuilder directives = new();

        foreach (MintDirective mint in _mintDirectives)
        {
            if (mint.Redeemer is { } redeemer)
            {
                _ = directives.AddMint(mint.Policy, redeemer);
            }
        }

        foreach (WithdrawalDirective wd in _withdrawalDirectives)
        {
            if (wd.Redeemer is { } redeemer)
            {
                _ = directives.AddReward(wd.RewardAddressHex, redeemer);
            }
        }

        RedeemerBuilder[] sources = [builder.RedeemerSet, directives];
        foreach (RedeemerBuilder source in sources)
        {
            if (source.Build(builder) is RedeemerMap targeted)
            {
                foreach ((RedeemerKey key, RedeemerValue value) in targeted.Value)
                {
                    int index = (int)key.Index;
                    int oldIndex = key.Tag == (int)RedeemerTag.Spend && previous is { } before ? before.BinarySearch(sorted[index], InputComparer) : index;
                    redeemerMap[key] = RedeemerValue.Create(value.Data, KeepUnits(key.Tag, oldIndex));
                }
            }
        }

        if (redeemerMap.Count > 0)
        {
            _ = builder.WriteRedeemers(RedeemerMap.Create(CborMap<RedeemerKey, RedeemerValue>.Create(redeemerMap)));
        }

        ExUnits KeepUnits(int tag, int index)
        {
            if (index >= 0 && old is { } existing)
            {
                foreach ((RedeemerKey key, RedeemerValue value) in existing.Value)
                {
                    if (key.Tag == tag && key.Index == (ulong)index)
                    {
                        return value.ExUnits;
                    }
                }
            }
            return PlaceholderExUnits;
        }
    }

    private static Script? ResolveScriptFromOutputs(List<ResolvedInput> holders, ScriptHash scriptHash)
    {
        foreach (ResolvedInput holder in holders)
        {
            if (holder.Output is PostAlonzoTransactionOutput { ScriptRef: { } scriptRef })
            {
                Script script = scriptRef.Deserialize<Script>();
                if (script.Hash() == scriptHash)
                {
                    return script;
                }
            }
        }
        return null;
    }

    private static byte[] ExtractScriptHash(TransactionOutput output) => output.Address.Slice(1, 28).ToArray();

    private static TransactionOutput BuildOutput(OutputDirective directive, ProtocolParams pparams)
    {
        if (directive.RawOutput is { } rawOutput)
        {
            return rawOutput;
        }

        OutputValue amount = directive.Amount!.Value;
        OutputBuilder ob = directive.AddressBytes is not null
            ? new OutputBuilder(directive.AddressBytes, amount)
            : new OutputBuilder(directive.Bech32Address!, amount);

        if (directive.DatumCbor is not null)
        {
            PlutusData datumValue = CborSerializer.Deserialize<PlutusData>(directive.DatumCbor);
            _ = ob.WithInlineDatum(datumValue);
        }

        if (directive.ScriptRef is { } scriptRef)
        {
            _ = ob.WithScriptRef(scriptRef);
        }

        return ob.Build(pparams.AdaPerUTxOByte);
    }

    private static MultiAssetMint BuildMintValue(MintDirective mint)
    {
        MintBuilder mb = MintBuilder.Create();
        foreach (KeyValuePair<string, long> asset in mint.Assets)
        {
            _ = mb.AddToken(mint.Policy, asset.Key, asset.Value);
        }

        return mb.Build();
    }

    private sealed record InputDirective(ResolvedInput Utxo, PlutusData? Redeemer, PlutusData? Datum);

    private sealed class OutputDirective
    {
        public string? Bech32Address { get; }
        public byte[]? AddressBytes { get; set; }
        public OutputValue? Amount { get; }
        public byte[]? DatumCbor { get; }
        public Script? ScriptRef { get; }
        public TransactionOutput? RawOutput { get; }
        public bool Burn { get; init; }

        public OutputDirective(string bech32Address, OutputValue amount, byte[]? datumCbor = null, Script? scriptRef = null)
        {
            Bech32Address = bech32Address;
            Amount = amount;
            DatumCbor = datumCbor;
            ScriptRef = scriptRef;
        }

        public OutputDirective(byte[] addressBytes, OutputValue amount, byte[]? datumCbor = null, Script? scriptRef = null)
        {
            AddressBytes = addressBytes;
            Amount = amount;
            DatumCbor = datumCbor;
            ScriptRef = scriptRef;
        }

        public OutputDirective(TransactionOutput rawOutput) => RawOutput = rawOutput;
    }

    private sealed record MintDirective(
        PolicyId Policy,
        Dictionary<string, long> Assets,
        Script? Script,
        NativeScript? NativeScript,
        PlutusData? Redeemer)
    {
        public ScriptHash? ScriptRefHash { get; init; }
    }

    private sealed record CertificateDirective(
        Certificate Certificate,
        Script? Script = null,
        PlutusData? Redeemer = null);

    private sealed record WithdrawalDirective(
        string RewardAddressHex,
        ulong Amount,
        Script? Script = null,
        PlutusData? Redeemer = null)
    {
        public ScriptHash? ScriptRefHash { get; init; }
    }
}
