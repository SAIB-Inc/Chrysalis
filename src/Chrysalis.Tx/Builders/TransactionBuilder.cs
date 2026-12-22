using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Utils;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Fees;

namespace Chrysalis.Tx.Builders;

/// <summary>
/// Low-level fluent builder for constructing Cardano transactions.
/// Accumulates mutable state and constructs immutable CBOR types at Build() time.
/// </summary>
public class TransactionBuilder
{
    // ── Body ──

    private List<TransactionInput> _inputs = [];
    private List<TransactionOutput> _outputs = [];
    private List<Certificate>? _certificates;
    private byte[]? _auxDataHash;
    private byte[]? _scriptDataHash;
    private List<TransactionInput>? _collateral;
    private List<KeyHash>? _requiredSigners;
    private List<TransactionInput>? _referenceInputs;
    private List<ProposalProcedure>? _proposals;
    private ulong? _treasuryValue;
    internal ulong? Donation { get; private set; }
    // Keep both presence flags in the space formerly used by the nullable network ID.
    private (int NetworkId, bool HasNetworkId, bool HasRedeemers, bool HasChangeOutput, bool HasCollateralReturn) _compactState;
    private TransactionOutput _changeOutput;
    private TransactionOutput _collateralReturn;

    // ── Witnesses ──

    private List<VKeyWitness>? _vkeyWitnesses;
    private List<NativeScript>? _nativeScripts;
    private List<BootstrapWitness>? _bootstrapWitnesses;
    private readonly List<(ReadOnlyMemory<byte> Bytes, int Version)> _plutusScripts = [];
    private List<PlutusData>? _plutusData;
    private Redeemers _redeemers;

    // ── Withdrawals (incremental) ──

    private Dictionary<RewardAccount, ulong>? _withdrawalEntries;

    // ── Metadata (incremental) ──

    private Dictionary<ulong, TransactionMetadatum>? _metadata;

    // ── Auxiliary Data ──

    private PostAlonzoAuxiliaryDataMap? _auxiliaryData;

    // ── Properties ──

    /// <summary>Gets or sets the protocol parameters used for fee calculation.</summary>
    public ProtocolParams? ProtocolParams { get; set; }

    /// <summary>Gets or sets the change output for fee adjustment.</summary>
    public TransactionOutput? ChangeOutput
    {
        get => _compactState.HasChangeOutput ? _changeOutput : null;
        set
        {
            _changeOutput = value.GetValueOrDefault();
            _compactState.HasChangeOutput = value.HasValue;
        }
    }

    /// <summary>Gets or sets the change output index for fee adjustment.</summary>
    public int? ChangeOutputIndex { get; set; }

    /// <summary>Gets the redeemer builder for deferred index computation.</summary>
    public RedeemerBuilder RedeemerSet { get; } = new();

    /// <summary>Gets the aggregate witness requirements.</summary>
    public WitnessRequirements WitnessReqs { get; } = new();

    // ── Read-Only Accessors ──

    /// <summary>Gets the current transaction inputs.</summary>
    public IReadOnlyList<TransactionInput> Inputs => _inputs;

    /// <summary>Gets the current transaction outputs.</summary>
    public IReadOnlyList<TransactionOutput> Outputs => _outputs;

    /// <summary>Gets the current fee.</summary>
    public ulong Fee { get; private set; }

    /// <summary>Gets the first slot the transaction is valid in, or null for no lower bound.</summary>
    public ulong? ValidFrom { get; private set; }

    /// <summary>Gets the last slot the transaction is valid in (its time-to-live), or null for no upper bound.</summary>
    public ulong? ValidTo { get; private set; }

    /// <summary>Gets the current total collateral.</summary>
    public ulong? TotalCollateral { get; private set; }

    /// <summary>Gets the current mint.</summary>
    public MultiAssetMint? Mint { get; private set; }

    /// <summary>Gets the current collateral inputs.</summary>
    public IReadOnlyList<TransactionInput>? Collateral => _collateral;

    /// <summary>Gets the current reference inputs.</summary>
    public IReadOnlyList<TransactionInput>? ReferenceInputs => _referenceInputs;

    /// <summary>Gets the current required signers.</summary>
    public IReadOnlyList<KeyHash>? RequiredSigners => _requiredSigners;

    /// <summary>Gets the current redeemers.</summary>
    public Redeemers? Redeemers
    {
        get => _compactState.HasRedeemers ? _redeemers : null;
        private set
        {
            _redeemers = value.GetValueOrDefault();
            _compactState.HasRedeemers = value.HasValue;
        }
    }

    /// <summary>Gets the current Plutus data set.</summary>
    public IReadOnlyList<PlutusData>? PlutusDataSet => _plutusData;

    /// <summary>Gets the current certificates.</summary>
    public CborList<Certificate>? Certificates => WrapIfNotNull(_certificates);

    /// <summary>Gets the current certificates as a list.</summary>
    public IReadOnlyList<Certificate>? CertificatesList => _certificates;

    /// <summary>Gets the current withdrawals.</summary>
    public Withdrawals? CurrentWithdrawals { get; private set; }

    internal int? NetworkId => _compactState.HasNetworkId ? _compactState.NetworkId : null;

    /// <summary>Gets the current collateral return output.</summary>
    public TransactionOutput? CollateralReturn
    {
        get => _compactState.HasCollateralReturn ? _collateralReturn : null;
        private set
        {
            _collateralReturn = value.GetValueOrDefault();
            _compactState.HasCollateralReturn = value.HasValue;
        }
    }

    /// <summary>Gets the current proposal procedures.</summary>
    public CborList<ProposalProcedure>? ProposalProcedures => WrapIfNotNull(_proposals);

    // ── Constructor ──

    /// <summary>Creates a new empty TransactionBuilder.</summary>
    public TransactionBuilder() { }

    /// <summary>Creates a new TransactionBuilder with protocol parameters.</summary>
    public static TransactionBuilder Create(ProtocolParams protocolParams) => new() { ProtocolParams = protocolParams };

    // ── Inputs ──

    /// <summary>Adds a transaction input.</summary>
    public TransactionBuilder AddInput(TransactionInput input)
    {
        _inputs.Add(input);
        return this;
    }

    /// <summary>Adds a transaction input from its transaction id and index.</summary>
    public TransactionBuilder AddInput(TxId txId, ulong index)
    {
        _inputs.Add(TransactionInput.Create(txId, index));
        return this;
    }

    /// <summary>Adds a transaction input from "txHash#index" format.</summary>
    public TransactionBuilder AddInput(string utxoRef)
    {
        ArgumentNullException.ThrowIfNull(utxoRef);
        (string txHash, ulong index) = ParseUtxoRef(utxoRef);
        return AddInput(TxId.Parse(txHash), index);
    }

    /// <summary>
    /// Adds an input built with <see cref="InputBuilder"/>, automatically tracking
    /// witness requirements, scripts, datums, and redeemers.
    /// </summary>
    public TransactionBuilder AddInput(InputBuilderResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _inputs.Add(result.Input);
        WitnessReqs.Add(result.Requirements);
        _ = RedeemerSet.AddSpend(result);

        foreach (Script script in result.Requirements.ScriptWitnesses)
        {
            _ = AddPlutusScript(script);
        }

        foreach (PlutusData datum in result.Requirements.Datums)
        {
            _ = AddPlutusData(datum);
        }

        foreach (KeyHash signer in result.Requirements.RequiredSigners)
        {
            _ = AddRequiredSigner(signer);
        }

        return this;
    }

    /// <summary>Replaces all transaction inputs.</summary>
    public TransactionBuilder SetInputs(List<TransactionInput> inputs)
    {
        _inputs = [.. inputs];
        return this;
    }

    // ── Outputs ──

    /// <summary>Adds a raw transaction output.</summary>
    public TransactionBuilder AddOutput(TransactionOutput output, bool isChange = false) => AddOutputInternal(output, isChange);

    /// <summary>Adds an output with a bech32 address and value.</summary>
    public TransactionBuilder AddOutput(string bech32Address, OutputValue amount, bool isChange = false) =>
        AddOutput(new OutputBuilder(bech32Address, amount) { }, isChange);

    /// <summary>Adds an output with raw address bytes and value.</summary>
    public TransactionBuilder AddOutput(byte[] addressBytes, OutputValue amount, bool isChange = false) =>
        AddOutput(new OutputBuilder(addressBytes, amount), isChange);

    /// <summary>Adds an output with an inline datum.</summary>
    public TransactionBuilder AddOutput<T>(string bech32Address, OutputValue amount, T datum, bool isChange = false) where T : ICborType =>
        AddOutput(new OutputBuilder(bech32Address, amount).WithInlineDatum(datum), isChange);

    /// <summary>Adds an output with an inline datum (byte[] address).</summary>
    public TransactionBuilder AddOutput<T>(byte[] addressBytes, OutputValue amount, T datum, bool isChange = false) where T : ICborType =>
        AddOutput(new OutputBuilder(addressBytes, amount).WithInlineDatum(datum), isChange);

    /// <summary>Adds an output with an inline datum and script reference.</summary>
    public TransactionBuilder AddOutput<T>(string bech32Address, OutputValue amount, T datum, Script scriptRef, bool isChange = false) where T : ICborType =>
        AddOutput(new OutputBuilder(bech32Address, amount).WithInlineDatum(datum).WithScriptRef(scriptRef), isChange);

    /// <summary>Adds an output with an inline datum and script reference (byte[] address).</summary>
    public TransactionBuilder AddOutput<T>(byte[] addressBytes, OutputValue amount, T datum, Script scriptRef, bool isChange = false) where T : ICborType =>
        AddOutput(new OutputBuilder(addressBytes, amount).WithInlineDatum(datum).WithScriptRef(scriptRef), isChange);

    /// <summary>Adds a fully configured output from an OutputBuilder.</summary>
    public TransactionBuilder AddOutput(OutputBuilder output, bool isChange = false)
    {
        ArgumentNullException.ThrowIfNull(output);
        return AddOutputInternal(output.Build(ProtocolParams?.AdaPerUTxOByte), isChange || output.IsChange);
    }

    internal TransactionBuilder AddOutputInternal(TransactionOutput output, bool isChange)
    {
        if (isChange)
        {
            ChangeOutput = output;
            ChangeOutputIndex = _outputs.Count;
        }

        _outputs.Add(output);
        return this;
    }

    /// <summary>Replaces all transaction outputs.</summary>
    public TransactionBuilder SetOutputs(List<TransactionOutput> outputs)
    {
        _outputs = [.. outputs];
        return this;
    }

    // ── Fee / TTL / Validity ──

    /// <summary>Sets the transaction fee.</summary>
    public TransactionBuilder SetFee(ulong feeAmount)
    {
        Fee = feeAmount;
        return this;
    }

    /// <summary>Sets the last slot the transaction is valid in (its time-to-live).</summary>
    public TransactionBuilder SetValidTo(ulong slot)
    {
        ValidTo = slot;
        return this;
    }

    /// <summary>Sets the first slot the transaction is valid in.</summary>
    public TransactionBuilder SetValidFrom(ulong slot)
    {
        ValidFrom = slot;
        return this;
    }

    // ── Certificates / Withdrawals ──

    /// <summary>Adds a certificate.</summary>
    public TransactionBuilder AddCertificate(Certificate certificate)
    {
        (_certificates ??= []).Add(certificate);
        return this;
    }

    /// <summary>Adds a certificate with a Plutus script witness, automatically tracking redeemers and scripts.</summary>
    public TransactionBuilder AddCertificate(Certificate certificate, Script script, PlutusData redeemer, params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(requiredSigners);
        (_certificates ??= []).Add(certificate);
        _ = AddPlutusScript(script);
        _ = RedeemerSet.AddCert(_certificates.Count - 1, redeemer);
        AddSignersInternal(requiredSigners);
        return this;
    }

    /// <summary>Adds a certificate with a Plutus script witness, taking the redeemer as any typed value.</summary>
    public TransactionBuilder AddCertificate(Certificate certificate, Script script, ICborType redeemer, params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        return AddCertificate(certificate, script, TxBuilder.ToPlutusData(redeemer), requiredSigners);
    }

    /// <summary>Sets the withdrawals (replaces any existing).</summary>
    public TransactionBuilder SetWithdrawals(Withdrawals withdrawals)
    {
        CurrentWithdrawals = withdrawals;
        return this;
    }

    /// <summary>Adds a withdrawal from a reward address.</summary>
    public TransactionBuilder AddWithdrawal(string rewardAddressHex, ulong amount)
    {
        (_withdrawalEntries ??= [with(CborMap<RewardAccount, ulong>.KeyComparer)])[new RewardAccount(Convert.FromHexString(rewardAddressHex))] = amount;
        return this;
    }

    /// <summary>Adds a withdrawal with a Plutus script witness, automatically tracking redeemers and scripts.</summary>
    public TransactionBuilder AddWithdrawal(string rewardAddressHex, ulong amount, Script script, PlutusData redeemer, params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(requiredSigners);
        (_withdrawalEntries ??= [with(CborMap<RewardAccount, ulong>.KeyComparer)])[new RewardAccount(Convert.FromHexString(rewardAddressHex))] = amount;
        _ = AddPlutusScript(script);
        _ = RedeemerSet.AddReward(rewardAddressHex, redeemer);
        AddSignersInternal(requiredSigners);
        return this;
    }

    /// <summary>Adds a withdrawal with a Plutus script witness, taking the redeemer as any typed value.</summary>
    public TransactionBuilder AddWithdrawal(string rewardAddressHex, ulong amount, Script script, ICborType redeemer, params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        return AddWithdrawal(rewardAddressHex, amount, script, TxBuilder.ToPlutusData(redeemer), requiredSigners);
    }

    // ── Minting ──

    /// <summary>Adds a mint operation, merging with any existing mints.</summary>
    public TransactionBuilder AddMint(MultiAssetMint mint)
    {
        if (Mint == null)
        {
            Mint = mint;
            return this;
        }

        Mint = MergeMints(Mint.Value, mint);
        return this;
    }

    /// <summary>Adds a single token mint/burn.</summary>
    public TransactionBuilder AddMint(PolicyId policy, string assetNameHex, long amount) =>
        AddMint(MintBuilder.Create().AddToken(policy, assetNameHex, amount).Build());

    /// <summary>Adds a single token mint/burn with a Plutus script witness, automatically tracking redeemers and scripts.</summary>
    public TransactionBuilder AddMint(PolicyId policy, string assetNameHex, long amount, Script script, PlutusData redeemer, params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(requiredSigners);
        _ = AddMint(policy, assetNameHex, amount);
        _ = AddPlutusScript(script);
        _ = RedeemerSet.AddMint(policy, redeemer);
        AddSignersInternal(requiredSigners);
        return this;
    }

    /// <summary>Adds a single token mint/burn with a Plutus script witness, taking the redeemer as any typed value.</summary>
    public TransactionBuilder AddMint(PolicyId policy, string assetNameHex, long amount, Script script, ICborType redeemer, params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        return AddMint(policy, assetNameHex, amount, script, TxBuilder.ToPlutusData(redeemer), requiredSigners);
    }

    /// <summary>Adds a mint operation with a Plutus script witness, automatically tracking redeemers and scripts.</summary>
    public TransactionBuilder AddMint(MultiAssetMint mint, Script script, PlutusData redeemer, params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(requiredSigners);
        _ = AddMint(mint);
        PolicyId policy = new(script.Hash().AsSpan());
        _ = AddPlutusScript(script);
        _ = RedeemerSet.AddMint(policy, redeemer);
        AddSignersInternal(requiredSigners);
        return this;
    }

    /// <summary>Adds a mint operation with a Plutus script witness, taking the redeemer as any typed value.</summary>
    public TransactionBuilder AddMint(MultiAssetMint mint, Script script, ICborType redeemer, params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        return AddMint(mint, script, TxBuilder.ToPlutusData(redeemer), requiredSigners);
    }

    /// <summary>Replaces the entire mint operation.</summary>
    public TransactionBuilder SetMint(MultiAssetMint mint)
    {
        Mint = mint;
        return this;
    }

    // ── Collateral ──

    /// <summary>Adds a collateral input.</summary>
    public TransactionBuilder AddCollateral(TransactionInput collateral)
    {
        (_collateral ??= []).Add(collateral);
        return this;
    }

    /// <summary>Adds a collateral input from its transaction id and index.</summary>
    public TransactionBuilder AddCollateral(TxId txId, ulong index)
    {
        (_collateral ??= []).Add(TransactionInput.Create(txId, index));
        return this;
    }

    /// <summary>Adds a collateral input from "txHash#index" format.</summary>
    public TransactionBuilder AddCollateral(string utxoRef)
    {
        ArgumentNullException.ThrowIfNull(utxoRef);
        (string txHash, ulong index) = ParseUtxoRef(utxoRef);
        return AddCollateral(TxId.Parse(txHash), index);
    }

    /// <summary>Clears all collateral inputs.</summary>
    public TransactionBuilder ClearCollateral()
    {
        _collateral = null;
        return this;
    }

    /// <summary>Sets the collateral return output.</summary>
    public TransactionBuilder SetCollateralReturn(TransactionOutput collateralReturn)
    {
        CollateralReturn = collateralReturn;
        return this;
    }

    /// <summary>Clears the collateral return output.</summary>
    public TransactionBuilder ClearCollateralReturn()
    {
        CollateralReturn = null;
        return this;
    }

    /// <summary>Sets the total collateral amount.</summary>
    public TransactionBuilder SetTotalCollateral(ulong totalCollateral)
    {
        TotalCollateral = totalCollateral;
        return this;
    }

    // ── Reference Inputs ──

    /// <summary>Adds a reference input.</summary>
    public TransactionBuilder AddReferenceInput(TransactionInput referenceInput)
    {
        (_referenceInputs ??= []).Add(referenceInput);
        return this;
    }

    /// <summary>Adds a reference input from its transaction id and index.</summary>
    public TransactionBuilder AddReferenceInput(TxId txId, ulong index)
    {
        (_referenceInputs ??= []).Add(TransactionInput.Create(txId, index));
        return this;
    }

    /// <summary>Adds a reference input from "txHash#index" format.</summary>
    public TransactionBuilder AddReferenceInput(string utxoRef)
    {
        ArgumentNullException.ThrowIfNull(utxoRef);
        (string txHash, ulong index) = ParseUtxoRef(utxoRef);
        return AddReferenceInput(TxId.Parse(txHash), index);
    }

    /// <summary>Replaces all reference inputs.</summary>
    public TransactionBuilder SetReferenceInputs(List<TransactionInput> referenceInputs)
    {
        _referenceInputs = [.. referenceInputs];
        return this;
    }

    // ── Required Signers ──

    /// <summary>Adds a required signer key hash (deduplicates).</summary>
    public TransactionBuilder AddRequiredSigner(KeyHash signer)
    {
        _requiredSigners ??= [];
        if (!_requiredSigners.Contains(signer))
        {
            _requiredSigners.Add(signer);
        }
        return this;
    }

    // ── Governance ──

    /// <summary>Sets the voting procedures.</summary>
    public TransactionBuilder SetVotingProcedures(VotingProcedures votingProcedures)
    {
        Votes = votingProcedures;
        return this;
    }

    /// <summary>Adds a governance proposal procedure.</summary>
    public TransactionBuilder AddProposalProcedure(ProposalProcedure proposal)
    {
        (_proposals ??= []).Add(proposal);
        return this;
    }

    /// <summary>Sets the treasury value.</summary>
    public TransactionBuilder SetTreasuryValue(ulong treasuryValue)
    {
        _treasuryValue = treasuryValue;
        return this;
    }

    /// <summary>Sets the donation amount.</summary>
    public TransactionBuilder SetDonation(ulong donation)
    {
        Donation = donation;
        return this;
    }

    // ── Hashes / Auxiliary Data ──

    /// <summary>Sets the auxiliary data hash; null clears it.</summary>
    public TransactionBuilder SetAuxiliaryDataHash(Hash32? hash)
    {
        _auxDataHash = hash?.ToArray();
        return this;
    }

    // The library's own callers hold a fresh 32-byte array and keep the no-copy path; a second public overload on the array would make `null` ambiguous.
    internal TransactionBuilder SetAuxiliaryDataHashBytes(byte[]? hash)
    {
        _auxDataHash = hash is null ? null : CheckedHash(hash);
        return this;
    }

    /// <summary>Sets the script data hash; null clears it.</summary>
    public TransactionBuilder SetScriptDataHash(Hash32? hash)
    {
        _scriptDataHash = hash?.ToArray();
        return this;
    }

    internal TransactionBuilder SetScriptDataHashBytes(byte[]? hash)
    {
        _scriptDataHash = hash is null ? null : CheckedHash(hash);
        return this;
    }

    // The two hash fields stay bytes: a 32-byte value in a field would make every builder 50 bytes larger. The length is checked here, at the call, and the value is typed again in BuildBody.
    private static byte[] CheckedHash(byte[] hash)
    {
        _ = new Hash32(hash);
        return hash;
    }

    /// <summary>Sets the network ID.</summary>
    public TransactionBuilder SetNetworkId(int networkId)
    {
        _compactState.NetworkId = networkId;
        _compactState.HasNetworkId = true;
        return this;
    }

    // ── Witnesses ──

    /// <summary>Clears all VKey witnesses (used to remove placeholder witnesses after fee estimation).</summary>
    public TransactionBuilder ClearVKeyWitnesses()
    {
        _vkeyWitnesses = null;
        return this;
    }

    /// <summary>Adds a VKey witness.</summary>
    public TransactionBuilder AddVKeyWitness(VKeyWitness witness)
    {
        (_vkeyWitnesses ??= []).Add(witness);
        return this;
    }

    /// <summary>Adds a native script.</summary>
    public TransactionBuilder AddNativeScript(NativeScript script)
    {
        (_nativeScripts ??= []).Add(script);
        return this;
    }

    /// <summary>Adds a bootstrap witness.</summary>
    public TransactionBuilder AddBootstrapWitness(BootstrapWitness witness)
    {
        (_bootstrapWitnesses ??= []).Add(witness);
        return this;
    }

    /// <summary>Adds a Plutus script, automatically routing by version.</summary>
    public TransactionBuilder AddPlutusScript(Script script)
    {
        _plutusScripts.Add((script.Bytes(), script.Version()));
        return this;
    }

    /// <summary>Adds a Plutus V1 script.</summary>
    public TransactionBuilder AddPlutusV1Script(ReadOnlyMemory<byte> script)
    {
        _plutusScripts.Add((script, 1));
        return this;
    }

    /// <summary>Adds a Plutus V1 script from hex.</summary>
    public TransactionBuilder AddPlutusV1Script(string scriptHex)
    {
        _plutusScripts.Add((Convert.FromHexString(scriptHex), 1));
        return this;
    }

    /// <summary>Adds a Plutus V2 script.</summary>
    public TransactionBuilder AddPlutusV2Script(ReadOnlyMemory<byte> script)
    {
        _plutusScripts.Add((script, 2));
        return this;
    }

    /// <summary>Adds a Plutus V2 script from hex.</summary>
    public TransactionBuilder AddPlutusV2Script(string scriptHex)
    {
        _plutusScripts.Add((Convert.FromHexString(scriptHex), 2));
        return this;
    }

    /// <summary>Adds a Plutus V3 script.</summary>
    public TransactionBuilder AddPlutusV3Script(ReadOnlyMemory<byte> script)
    {
        _plutusScripts.Add((script, 3));
        return this;
    }

    /// <summary>Adds a Plutus V3 script from hex.</summary>
    public TransactionBuilder AddPlutusV3Script(string scriptHex)
    {
        _plutusScripts.Add((Convert.FromHexString(scriptHex), 3));
        return this;
    }

    /// <summary>Adds Plutus data to the witness set.</summary>
    public TransactionBuilder AddPlutusData(PlutusData data)
    {
        (_plutusData ??= []).Add(data);
        return this;
    }

    /// <summary>
    /// Sets the redeemers directly (manual override).
    /// Prefer using AddInput(InputBuilderResult), AddMint with script, or AddCertificate with script
    /// which auto-populate RedeemerSet. Only use this for pre-built redeemers.
    /// </summary>
    public TransactionBuilder SetRedeemers(Redeemers redeemers)
    {
        RedeemersSetByIndex = true;
        return WriteRedeemers(redeemers);
    }

    internal TransactionBuilder WriteRedeemers(Redeemers redeemers)
    {
        Redeemers = redeemers;
        return this;
    }

    // ── Auxiliary Data / Metadata ──

    /// <summary>Sets the auxiliary data (replaces any existing).</summary>
    public TransactionBuilder SetAuxiliaryData(PostAlonzoAuxiliaryDataMap data)
    {
        _auxiliaryData = data;
        _metadata = null;
        return this;
    }

    /// <summary>Sets the metadata (replaces any existing).</summary>
    public TransactionBuilder SetMetadata(Metadata metadata)
    {
        _auxiliaryData = PostAlonzoAuxiliaryDataMap.Create(transactionMetadata: metadata);
        _metadata = null;
        return this;
    }

    /// <summary>Adds a metadata entry under the given label.</summary>
    public TransactionBuilder AddMetadata(ulong label, TransactionMetadatum value)
    {
        (_metadata ??= [])[label] = value;
        return this;
    }

    // ── Build ──

    /// <summary>Builds the transaction body.</summary>
    public ConwayTransactionBody BuildBody()
    {
        BuildCount.Increment();
        IntegrateWithdrawals();

        return ConwayTransactionBody.Create(
            inputs: CborList.Create(_inputs, hasSetTag: true),
            outputs: CborList.Create(_outputs),
            fee: Fee,
            timeToLive: ValidTo,
            certificates: WrapIfNotNull(_certificates),
            withdrawals: CurrentWithdrawals,
            auxiliaryDataHash: _auxDataHash is { } auxHash ? new Hash32(auxHash) : null,
            validityIntervalStart: ValidFrom,
            mint: Mint,
            scriptDataHash: _scriptDataHash is { } dataHash ? new Hash32(dataHash) : null,
            collateral: WrapIfNotNull(_collateral),
            requiredSigners: WrapIfNotNull(_requiredSigners),
            networkId: NetworkId,
            collateralReturn: CollateralReturn,
            totalCollateral: TotalCollateral,
            referenceInputs: WrapIfNotNull(_referenceInputs),
            votingProcedures: Votes,
            proposalProcedures: WrapIfNotNull(_proposals),
            treasuryValue: _treasuryValue,
            donation: Donation);
    }

    /// <summary>Builds the witness set.</summary>
    /// <exception cref="NotSupportedException">A Plutus V4 script was added: the Conway witness set holds Plutus V1 to V3 scripts only.</exception>
    public PostAlonzoTransactionWitnessSet BuildWitnessSet()
    {
        IntegrateRedeemerSet();

        List<ReadOnlyMemory<byte>>? v1 = null, v2 = null, v3 = null;
        foreach ((ReadOnlyMemory<byte> bytes, int version) in _plutusScripts)
        {
            switch (version)
            {
                case 1: (v1 ??= []).Add(bytes); break;
                case 2: (v2 ??= []).Add(bytes); break;
                case 3: (v3 ??= []).Add(bytes); break;
                default: throw new NotSupportedException($"Unsupported Plutus version {version}.");
            }
        }

        return PostAlonzoTransactionWitnessSet.Create(
            vKeyWitnesses: WrapIfNotNull(_vkeyWitnesses),
            nativeScripts: WrapIfNotNull(_nativeScripts),
            bootstrapWitnesses: WrapIfNotNull(_bootstrapWitnesses),
            plutusV1Scripts: WrapIfNotNull(v1),
            plutusDataSet: WrapIfNotNull(_plutusData),
            redeemers: Redeemers,
            plutusV2Scripts: WrapIfNotNull(v2),
            plutusV3Scripts: WrapIfNotNull(v3));
    }

    /// <summary>Builds and returns the complete transaction.</summary>
    /// <exception cref="NotSupportedException">A Plutus V4 script was added: the Conway witness set holds Plutus V1 to V3 scripts only.</exception>
    public Transaction Build() => BuildPostMary();

    internal PostMaryTransaction BuildPostMary() => PostMaryTransaction.Create(BuildBody(), BuildWitnessSet(), true, BuildAuxiliaryData() is { } aux ? aux : null);

    internal IReadOnlyList<TransactionInput>? CollateralInputs => _collateral;
    internal IReadOnlyList<NativeScript>? NativeScripts => _nativeScripts;
    internal IReadOnlyList<(ReadOnlyMemory<byte> Bytes, int Version)> PlutusScripts => _plutusScripts;
    internal VotingProcedures? Votes { get; private set; }
    internal bool RedeemersSetByIndex { get; private set; }

    internal void RejectSignatures()
    {
        if (_vkeyWitnesses is { Count: > 0 } || _bootstrapWitnesses is { Count: > 0 })
        {
            throw new InvalidOperationException("The draft carries a signature; sign the transaction that CompleteAsync returns.");
        }
    }

    internal PostAlonzoAuxiliaryDataMap? BuildAuxiliaryData()
    {
        IntegrateMetadata();
        return _auxiliaryData;
    }

    internal (PostMaryTransaction Draft, ulong SigningDelta) BuildDraft(WitnessRequirements requirements, int minimumKeys)
    {
        List<VKeyWitness>? keys = _vkeyWitnesses;
        List<BootstrapWitness>? bootstraps = _bootstrapWitnesses;
        int keyCount = keys?.Count ?? 0, bootstrapCount = bootstraps?.Count ?? 0;
        PostAlonzoTransactionWitnessSet unsigned = BuildWitnessSet();
        PostMaryTransaction signed;
        try
        {
            TransactionBuilderExtensions.AddPlaceholders(this, requirements, minimumKeys);
            signed = BuildPostMary();
        }
        finally
        {
            keys?.RemoveRange(keyCount, keys.Count - keyCount);
            bootstraps?.RemoveRange(bootstrapCount, bootstraps.Count - bootstrapCount);
            _vkeyWitnesses = keys;
            _bootstrapWitnesses = bootstraps;
        }

        ulong delta = checked(DraftSize.EncodedLength(signed.Witnesses) - DraftSize.EncodedLength(unsigned));
        return (PostMaryTransaction.Create(signed.Body, unsigned, signed.IsValid, signed.AuxiliaryData), delta);
    }

    // ── Integration (called at Build time) ──

    /// <summary>
    /// Auto-builds redeemers from RedeemerSet if no redeemers were set manually.
    /// Called by BuildWitnessSet() and available to extension methods.
    /// </summary>
    internal void IntegrateRedeemerSet()
    {
        if (Redeemers is not { } && RedeemerSet.HasRedeemers)
        {
            IntegrateWithdrawals();
            Redeemers = RedeemerSet.Build(this);
        }
    }

    internal void IntegrateWithdrawals()
    {
        if (_withdrawalEntries is not { Count: > 0 })
        {
            return;
        }

        Dictionary<RewardAccount, ulong> merged = CurrentWithdrawals is { } existing
            ? existing.Value.ToDictionary()
            : [with(CborMap<RewardAccount, ulong>.KeyComparer)];
        foreach (KeyValuePair<RewardAccount, ulong> kvp in _withdrawalEntries)
        {
            merged[kvp.Key] = kvp.Value;
        }

        CurrentWithdrawals = Withdrawals.Create(CborMap<RewardAccount, ulong>.Create(merged));
    }

    private void IntegrateMetadata()
    {
        if (_metadata is not { Count: > 0 })
        {
            return;
        }

        Dictionary<ulong, TransactionMetadatum> merged = _auxiliaryData?.TransactionMetadata?.Value is { } existing
            ? existing.ToDictionary()
            : [];
        foreach (KeyValuePair<ulong, TransactionMetadatum> kvp in _metadata)
        {
            merged[kvp.Key] = kvp.Value;
        }

        Metadata metadata = Metadata.Create(merged);
        _auxiliaryData = PostAlonzoAuxiliaryDataMap.Create(
            transactionMetadata: metadata,
            nativeScripts: _auxiliaryData?.NativeScripts,
            plutusV1Scripts: _auxiliaryData?.PlutusV1Scripts,
            plutusV2Scripts: _auxiliaryData?.PlutusV2Scripts,
            plutusV3Scripts: _auxiliaryData?.PlutusV3Scripts);
    }

    // ── Helpers ──

    private void AddSignersInternal(KeyHash[] requiredSigners)
    {
        foreach (KeyHash signer in requiredSigners)
        {
            _ = AddRequiredSigner(signer);
        }
    }

    private static CborList<T>? WrapIfNotNull<T>(List<T>? list) =>
        list is not null ? CborList.Create(list, hasSetTag: true) : null;

    private static (string TxHash, ulong Index) ParseUtxoRef(string utxoRef)
    {
        ArgumentNullException.ThrowIfNull(utxoRef);
        int hashIndex = utxoRef.IndexOf('#', StringComparison.Ordinal);
        if (hashIndex <= 0 || hashIndex >= utxoRef.Length - 1)
        {
            throw new FormatException($"Invalid UTxO reference '{utxoRef}'. Expected format: txHash#index");
        }

        if (!ulong.TryParse(utxoRef.AsSpan(hashIndex + 1), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out ulong index))
        {
            throw new FormatException($"Invalid UTxO index in '{utxoRef}'. Index must be a non-negative integer.");
        }

        return (utxoRef[..hashIndex], index);
    }

    private static MultiAssetMint MergeMints(MultiAssetMint existingMint, MultiAssetMint newMint)
    {
        Dictionary<PolicyId, TokenBundleMint> result = [];

        foreach (KeyValuePair<PolicyId, TokenBundleMint> entry in existingMint.Value)
        {
            result[entry.Key] = entry.Value;
        }

        foreach (KeyValuePair<PolicyId, TokenBundleMint> entry in newMint.Value)
        {
            if (result.TryGetValue(entry.Key, out TokenBundleMint existing))
            {
                Dictionary<ReadOnlyMemory<byte>, long> merged = [with(ReadOnlyMemoryComparer.Instance)];
                foreach (KeyValuePair<ReadOnlyMemory<byte>, long> t in existing.Value)
                {
                    merged[t.Key] = t.Value;
                }

                foreach (KeyValuePair<ReadOnlyMemory<byte>, long> t in entry.Value.Value)
                {
                    merged[t.Key] = merged.TryGetValue(t.Key, out long amt) ? amt + t.Value : t.Value;
                }

                result[entry.Key] = TokenBundleMint.Create(CborMap<ReadOnlyMemory<byte>, long>.Create(merged));
            }
            else
            {
                result[entry.Key] = entry.Value;
            }
        }

        return MultiAssetMint.Create(CborMap<PolicyId, TokenBundleMint>.Create(result));
    }
}
