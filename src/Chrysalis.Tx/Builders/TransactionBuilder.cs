using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Serialization;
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
    private (int NetworkId, bool HasNetworkId, bool HasRedeemers, bool HasCollateralReturn, bool AuxHashMade, bool ScriptHashMade, bool Dijkstra) _compactState;
    private TransactionOutput _collateralReturn;

    private List<VKeyWitness>? _vkeyWitnesses;
    private List<NativeScript>? _nativeScripts;
    private List<BootstrapWitness>? _bootstrapWitnesses;
    private readonly List<Script> _plutusScripts = [];
    private List<PlutusData>? _plutusData;
    private Redeemers _redeemers;
    // RedeemerSet's count of stored redeemers when the redeemers were last built or written, or -1 once the inputs, the mint, the withdrawals or the certificates changed since.
    private int _redeemersRead = -1;

    private Dictionary<RewardAccount, ulong>? _withdrawalEntries;

    private Dictionary<ulong, TransactionMetadatum>? _metadata;

    private PostAlonzoAuxiliaryDataMap? _auxiliaryData;

    /// <summary>Gets or sets the protocol parameters used for fee calculation.</summary>
    public ProtocolParams? ProtocolParams { get; set; }

    /// <summary>Gets the era whose form <see cref="Build"/> writes: Conway, unless <see cref="SetEra"/> chose Dijkstra.</summary>
    public Era Era => _compactState.Dijkstra ? Era.Dijkstra : Era.Conway;

    /// <summary>Gets the output marked as the change, or null when none is marked; mark one with <see cref="AddOutput(TransactionOutput, bool)"/> and isChange, or with <see cref="OutputBuilder.AsChange"/>. Of a change split over several outputs, it is the last.</summary>
    public TransactionOutput? ChangeOutput => ChangeOutputIndex is { } index ? _outputs[index] : null;

    /// <summary>Gets the index of the output marked as the change, or null when none is marked. Of a change split over several outputs, it is the last.</summary>
    public int? ChangeOutputIndex { get; internal set { field = value; ChangeFee = null; ChangeParts = 0; } }

    // The fee the last CalculateFee took from the marked change, or the whole of a change it dropped: the next CalculateFee adds it back to what the change has to spend.
    internal ulong? ChangeFee { get; set; }

    // How many outputs right before the marked change hold the tokens it had no room for: the library removes them with it.
    internal int ChangeParts { get; set; }

    /// <summary>Gets the redeemer builder for deferred index computation.</summary>
    public RedeemerBuilder RedeemerSet { get; } = new();

    /// <summary>Gets the current transaction inputs.</summary>
    public IReadOnlyList<TransactionInput> Inputs => _inputs;

    /// <summary>Gets the current transaction outputs.</summary>
    public IReadOnlyList<TransactionOutput> Outputs => _outputs;

    /// <summary>Gets the current fee.</summary>
    public ulong Fee { get; private set; }

    /// <summary>Gets the first slot the transaction is valid in, or null for no lower bound.</summary>
    public ulong? ValidFrom { get; private set; }

    /// <summary>Gets the first slot the transaction is no longer valid in (its time-to-live), or null for no upper bound.</summary>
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

    /// <summary>Gets the redeemers as last built or set. A build after a change to the inputs, the mint, the withdrawals, the certificates or <see cref="RedeemerSet"/> builds them again, unless they were set with <see cref="SetRedeemers"/>.</summary>
    public Redeemers? Redeemers
    {
        get => _compactState.HasRedeemers ? _redeemers : null;
        private set
        {
            _redeemers = value.GetValueOrDefault();
            _compactState.HasRedeemers = value.HasValue;
        }
    }

    /// <summary>Gets the Plutus data added so far, each add kept; <see cref="BuildWitnessSet"/> writes each datum once.</summary>
    public IReadOnlyList<PlutusData>? PlutusDataSet => _plutusData;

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
    public CborList<ProposalProcedure>? ProposalProcedures => WrapIfAny(_proposals);

    /// <summary>Creates a new empty TransactionBuilder.</summary>
    public TransactionBuilder() { }

    /// <summary>Creates a new TransactionBuilder with protocol parameters.</summary>
    public static TransactionBuilder Create(ProtocolParams protocolParams) => new() { ProtocolParams = protocolParams };

    /// <summary>
    /// Chooses the era whose form <see cref="Build"/> writes; a network takes the Dijkstra form from protocol version 12. That form has no validity flag, holds Plutus V4 scripts and has its redeemers as a map:
    /// a list given with <see cref="SetRedeemers"/> is written as one, with the last entry of a target it repeats, as it is in the Conway form when the parameters name version 12 or later; a hash given with <see cref="SetScriptDataHash"/> must then be made from the map.
    /// The body is the same in both, and so are the transaction id and the signatures. A script data hash that CalculateFee made is dropped.
    /// </summary>
    /// <param name="era">Conway, the default, or Dijkstra.</param>
    /// <exception cref="ArgumentOutOfRangeException">The era is another one.</exception>
    public TransactionBuilder SetEra(Era era)
    {
        _compactState.Dijkstra = Written(era) is Era.Dijkstra;
        DropMadeScriptDataHash();
        return this;
    }

    internal static Era Written(Era era) => era is Era.Conway or Era.Dijkstra ? era
        : throw new ArgumentOutOfRangeException(nameof(era), era, "The builders write Conway and Dijkstra transactions.");

    /// <summary>Adds a transaction input.</summary>
    /// <exception cref="InvalidOperationException">The builder already spends this input (the same transaction id and index).</exception>
    public TransactionBuilder AddInput(TransactionInput input)
    {
        RefuseRepeat(_inputs, input);
        return AppendInput(input);
    }

    /// <summary>Adds a transaction input from its transaction id and index.</summary>
    /// <exception cref="InvalidOperationException">The builder already spends this input (the same transaction id and index).</exception>
    public TransactionBuilder AddInput(TxId txId, ulong index) => AddInput(TransactionInput.Create(txId, index));

    /// <summary>Adds a transaction input from "txHash#index" format.</summary>
    /// <exception cref="InvalidOperationException">The builder already spends this input (the same transaction id and index).</exception>
    public TransactionBuilder AddInput(string utxoRef)
    {
        ArgumentNullException.ThrowIfNull(utxoRef);
        (string txHash, ulong index) = ParseUtxoRef(utxoRef);
        return AddInput(TxId.Parse(txHash), index);
    }

    /// <summary>
    /// Adds an input built with <see cref="InputBuilder"/>, automatically tracking
    /// scripts, datums, required signers, and redeemers.
    /// </summary>
    /// <exception cref="InvalidOperationException">The builder already spends this input (the same transaction id and index).</exception>
    public TransactionBuilder AddInput(InputBuilderResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _ = AddInput(result.Input);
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

    // Does not refuse a repeat: a template's hooks may still set its inputs anew, and the template refuses a repeat after them.
    internal TransactionBuilder AppendInput(TransactionInput input)
    {
        Retarget();
        _inputs.Add(input);
        return this;
    }

    /// <summary>Replaces all transaction inputs. The script and the datum an earlier AddInput added stay in the witness set, and the ledger refuses a script or a datum there that nothing uses: to drop them, start a new builder.</summary>
    /// <exception cref="InvalidOperationException">The list holds the same input twice (the same transaction id and index).</exception>
    public TransactionBuilder SetInputs(List<TransactionInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        List<TransactionInput> given = [];
        foreach (TransactionInput input in inputs)
        {
            RefuseRepeat(given, input);
            given.Add(input);
        }
        return ReplaceInputs(given);
    }

    // Does not refuse a repeat, as AppendInput does not: a template sets its inputs, a repeat among them, before its hooks and refuses it after them.
    internal TransactionBuilder ReplaceInputs(List<TransactionInput> inputs)
    {
        Retarget();
        _inputs = [.. inputs];
        return this;
    }

    /// <summary>Adds a raw transaction output.</summary>
    public TransactionBuilder AddOutput(TransactionOutput output, bool isChange = false) => AddOutputInternal(output, isChange);

    /// <summary>Adds a fully configured output from an OutputBuilder. An amount below the output's minimum is raised to it when the builder's protocol parameters give the ADA per UTxO byte.</summary>
    public TransactionBuilder AddOutput(OutputBuilder output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return AddOutputInternal(output.Build(ProtocolParams?.AdaPerUTxOByte), output.IsChange);
    }

    internal TransactionBuilder AddOutputInternal(TransactionOutput output, bool isChange)
    {
        if (isChange)
        {
            ChangeOutputIndex = _outputs.Count;
        }

        _outputs.Add(output);
        return this;
    }

    /// <summary>Replaces all transaction outputs. The change mark moves to the first output written as the same bytes as the change output; when the list holds none, the builder has no change and forgets the fee it took from it, or the change it dropped. A change split over several outputs stays whole when the list holds its other outputs right before it, written as the same bytes; otherwise only the last is the change and the others are payments like the rest. To edit the change, leave it out of the list and add it with <see cref="AddOutput(TransactionOutput, bool)"/> and isChange: true.</summary>
    public TransactionBuilder SetOutputs(List<TransactionOutput> outputs)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        int index = ChangeOutputIndex ?? -1;
        int at = index < 0 ? -1 : WrittenAt(outputs, _outputs[index]);
        int parts = at >= ChangeParts && Enumerable.Range(1, ChangeParts).All(back => HoldsWritten([outputs[at - back]], _outputs[index - back])) ? ChangeParts : 0;
        ulong? taken = at < 0 ? null : ChangeFee;
        ChangeOutputIndex = at < 0 ? null : at;
        ChangeFee = taken;
        ChangeParts = parts;
        return ReplaceOutputs(outputs);
    }

    // Keeps the change mark: the library sets the change's new coin in place, or removes the change and clears the mark itself.
    internal TransactionBuilder ReplaceOutputs(List<TransactionOutput> outputs)
    {
        _outputs = [.. outputs];
        return this;
    }

    /// <summary>Sets the transaction fee.</summary>
    public TransactionBuilder SetFee(ulong feeAmount)
    {
        Fee = feeAmount;
        return this;
    }

    /// <summary>Sets the first slot the transaction is no longer valid in (its time-to-live).</summary>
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

    /// <summary>Adds a certificate.</summary>
    public TransactionBuilder AddCertificate(Certificate certificate)
    {
        Retarget();
        (_certificates ??= []).Add(certificate);
        return this;
    }

    /// <summary>Adds a certificate with a Plutus script witness, automatically tracking redeemers and scripts.</summary>
    public TransactionBuilder AddCertificate(Certificate certificate, Script script, PlutusData redeemer, params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(requiredSigners);
        Retarget();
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

    /// <summary>Sets the withdrawals, replacing any existing, also those added by AddWithdrawal. The script and required signers of an earlier script AddWithdrawal stay, and its redeemer is used only if the new set holds that account. The ledger refuses that script when nothing uses it: to drop it, start a new builder.</summary>
    public TransactionBuilder SetWithdrawals(Withdrawals withdrawals)
    {
        foreach ((RewardAccount account, _) in withdrawals.Value)
        {
            _ = Account(account.Value);
        }
        Retarget();
        CurrentWithdrawals = withdrawals;
        _withdrawalEntries = null;
        return this;
    }

    /// <summary>Adds a withdrawal from a reward address. A later call for the same account replaces the amount: the ledger takes one withdrawal of the whole reward balance from an account.</summary>
    public TransactionBuilder AddWithdrawal(string rewardAddressHex, ulong amount)
    {
        Retarget();
        (_withdrawalEntries ??= [with(CborMap<RewardAccount, ulong>.KeyComparer)])[Account(Convert.FromHexString(rewardAddressHex))] = amount;
        return this;
    }

    /// <summary>Adds a withdrawal with a Plutus script witness, automatically tracking redeemers and scripts.</summary>
    public TransactionBuilder AddWithdrawal(string rewardAddressHex, ulong amount, Script script, PlutusData redeemer, params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(requiredSigners);
        Retarget();
        (_withdrawalEntries ??= [with(CborMap<RewardAccount, ulong>.KeyComparer)])[Account(Convert.FromHexString(rewardAddressHex))] = amount;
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

    internal static RewardAccount Account(ReadOnlyMemory<byte> bytes) =>
        bytes.Length == 29 ? new RewardAccount(bytes) : throw new ArgumentException("A reward account is 29 bytes.");

    /// <summary>Adds a mint operation, merging with any existing mints.</summary>
    public TransactionBuilder AddMint(MultiAssetMint mint)
    {
        Retarget();
        if (Mint == null)
        {
            Mint = MintBuilder.Create().AddMint(mint).Build();
            return this;
        }

        Mint = MintBuilder.Create().AddMint(Mint.Value).AddMint(mint).Build();
        return this;
    }

    /// <summary>Adds a single token mint/burn.</summary>
    public TransactionBuilder AddMint(PolicyId policy, string assetNameHex, long amount) =>
        AddMint(MintBuilder.Create().AddToken(policy, assetNameHex, amount).Build());

    /// <summary>Adds a single token mint/burn with a Plutus script witness, automatically tracking redeemers and scripts. The ledger runs a policy once, so a later redeemer for the same policy replaces the earlier one.</summary>
    public TransactionBuilder AddMint(PolicyId policy, string assetNameHex, long amount, Script script, PlutusData redeemer, params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(requiredSigners);
        _ = AddMint(policy, assetNameHex, amount);
        _ = AddPlutusScript(script);
        _ = RedeemerSet.AddMint(policy, redeemer);
        AddSignersInternal(requiredSigners);
        return this;
    }

    /// <summary>Adds a single token mint/burn with a Plutus script witness, taking the redeemer as any typed value. The ledger runs a policy once, so a later redeemer for the same policy replaces the earlier one.</summary>
    public TransactionBuilder AddMint(PolicyId policy, string assetNameHex, long amount, Script script, ICborType redeemer, params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        return AddMint(policy, assetNameHex, amount, script, TxBuilder.ToPlutusData(redeemer), requiredSigners);
    }

    /// <summary>Adds a mint operation with a Plutus script witness, automatically tracking redeemers and scripts. The ledger runs a policy once, so a later redeemer for the same policy replaces the earlier one.</summary>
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

    /// <summary>Adds a mint operation with a Plutus script witness, taking the redeemer as any typed value. The ledger runs a policy once, so a later redeemer for the same policy replaces the earlier one.</summary>
    public TransactionBuilder AddMint(MultiAssetMint mint, Script script, ICborType redeemer, params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        return AddMint(mint, script, TxBuilder.ToPlutusData(redeemer), requiredSigners);
    }

    /// <summary>Replaces the entire mint operation. The script an earlier AddMint added stays in the witness set, and the ledger refuses a script there that nothing uses: to drop it, start a new builder.</summary>
    public TransactionBuilder SetMint(MultiAssetMint mint)
    {
        Retarget();
        Mint = MintBuilder.Create().AddMint(mint).Build();
        return this;
    }

    /// <summary>Adds a collateral input (deduplicates).</summary>
    /// <remarks><see cref="TransactionBuilderExtensions.CalculateFee"/> adds no collateral return for it, so a failing script takes all of it unless you set one with <see cref="SetCollateralReturn(TransactionOutput)"/>; <see cref="TxBuilder.CompleteAsync(TransactionBuilder, CancellationToken)"/> adds the return.</remarks>
    public TransactionBuilder AddCollateral(TransactionInput collateral)
    {
        _collateral ??= [];
        if (!HoldsInput(_collateral, collateral))
        {
            _collateral.Add(collateral);
        }
        return this;
    }

    /// <summary>Adds a collateral input from its transaction id and index (deduplicates).</summary>
    /// <remarks><see cref="TransactionBuilderExtensions.CalculateFee"/> adds no collateral return for it, so a failing script takes all of it unless you set one with <see cref="SetCollateralReturn(TransactionOutput)"/>; <see cref="TxBuilder.CompleteAsync(TransactionBuilder, CancellationToken)"/> adds the return.</remarks>
    public TransactionBuilder AddCollateral(TxId txId, ulong index) => AddCollateral(TransactionInput.Create(txId, index));

    /// <summary>Adds a collateral input from "txHash#index" format (deduplicates).</summary>
    /// <remarks><see cref="TransactionBuilderExtensions.CalculateFee"/> adds no collateral return for it, so a failing script takes all of it unless you set one with <see cref="SetCollateralReturn(TransactionOutput)"/>; <see cref="TxBuilder.CompleteAsync(TransactionBuilder, CancellationToken)"/> adds the return.</remarks>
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

    /// <summary>Adds a reference input (deduplicates).</summary>
    public TransactionBuilder AddReferenceInput(TransactionInput referenceInput)
    {
        _referenceInputs ??= [];
        if (!HoldsInput(_referenceInputs, referenceInput))
        {
            _referenceInputs.Add(referenceInput);
        }
        return this;
    }

    /// <summary>Adds a reference input from its transaction id and index (deduplicates).</summary>
    public TransactionBuilder AddReferenceInput(TxId txId, ulong index) => AddReferenceInput(TransactionInput.Create(txId, index));

    /// <summary>Adds a reference input from "txHash#index" format (deduplicates).</summary>
    public TransactionBuilder AddReferenceInput(string utxoRef)
    {
        ArgumentNullException.ThrowIfNull(utxoRef);
        (string txHash, ulong index) = ParseUtxoRef(utxoRef);
        return AddReferenceInput(TxId.Parse(txHash), index);
    }

    /// <summary>Replaces all reference inputs (deduplicates).</summary>
    public TransactionBuilder SetReferenceInputs(List<TransactionInput> referenceInputs)
    {
        ArgumentNullException.ThrowIfNull(referenceInputs);
        _referenceInputs = [];
        foreach (TransactionInput referenceInput in referenceInputs)
        {
            _ = AddReferenceInput(referenceInput);
        }
        return this;
    }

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

    /// <summary>Sets the auxiliary data hash, which Build writes as given; null clears it.</summary>
    public TransactionBuilder SetAuxiliaryDataHash(Hash32? hash)
    {
        _auxDataHash = hash?.ToArray();
        _compactState.AuxHashMade = false;
        return this;
    }

    // The library's own callers hold a fresh 32-byte array and keep the no-copy path; a second public overload on the array would make `null` ambiguous.
    internal TransactionBuilder SetAuxiliaryDataHashBytes(byte[]? hash)
    {
        _auxDataHash = hash is null ? null : CheckedHash(hash);
        _compactState.AuxHashMade = hash is not null;
        return this;
    }

    /// <summary>Sets the script data hash, which Build writes as given; null clears it. A hash that CalculateFee made is dropped when the datums, the redeemers, the inputs, the mint, the withdrawals or the certificates change after it; a hash set here is not.</summary>
    public TransactionBuilder SetScriptDataHash(Hash32? hash)
    {
        _scriptDataHash = hash?.ToArray();
        _compactState.ScriptHashMade = false;
        return this;
    }

    internal TransactionBuilder SetScriptDataHashBytes(byte[]? hash)
    {
        _scriptDataHash = hash is null ? null : CheckedHash(hash);
        _compactState.ScriptHashMade = hash is not null;
        return this;
    }

    // What a hash the builder made was made from changed: that hash goes, and one set with SetScriptDataHash stays.
    internal void DropMadeScriptDataHash() => _scriptDataHash = _compactState.ScriptHashMade ? null : _scriptDataHash;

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

    /// <summary>Clears all VKey witnesses (used to remove placeholder witnesses after fee estimation).</summary>
    public TransactionBuilder ClearVKeyWitnesses()
    {
        _vkeyWitnesses = null;
        return this;
    }

    /// <summary>Adds a VKey witness (deduplicates).</summary>
    public TransactionBuilder AddVKeyWitness(VKeyWitness witness)
    {
        _vkeyWitnesses ??= [];
        if (!HoldsWritten(_vkeyWitnesses, witness))
        {
            _vkeyWitnesses.Add(witness);
        }
        return this;
    }

    /// <summary>Adds a native script.</summary>
    public TransactionBuilder AddNativeScript(NativeScript script)
    {
        (_nativeScripts ??= []).Add(script);
        return this;
    }

    /// <summary>Adds a bootstrap witness (deduplicates).</summary>
    public TransactionBuilder AddBootstrapWitness(BootstrapWitness witness)
    {
        _bootstrapWitnesses ??= [];
        if (!HoldsWritten(_bootstrapWitnesses, witness))
        {
            _bootstrapWitnesses.Add(witness);
        }
        return this;
    }

    /// <summary>Adds a Plutus script, automatically routing by version.</summary>
    public TransactionBuilder AddPlutusScript(Script script)
    {
        // A script with no Plutus bytes is refused here, not at Build.
        _ = script.Bytes();
        _plutusScripts.Add(script);
        return this;
    }

    // Takes out of the witness set each script whose hash `held` names: TxBuilder takes out a script that a spent or reference input holds, which the ledger refuses there.
    internal void DropScripts(Predicate<ScriptHash> held)
    {
        _ = _plutusScripts.RemoveAll(script => held(script.Hash()));
        _ = _nativeScripts?.RemoveAll(script => held(script.Hash()));
    }

    /// <summary>Adds a Plutus V1 script.</summary>
    public TransactionBuilder AddPlutusV1Script(ReadOnlyMemory<byte> script)
    {
        _plutusScripts.Add(PlutusV1Script.Create(script));
        return this;
    }

    /// <summary>Adds a Plutus V1 script from hex.</summary>
    public TransactionBuilder AddPlutusV1Script(string scriptHex)
    {
        _plutusScripts.Add(PlutusV1Script.Create(Convert.FromHexString(scriptHex)));
        return this;
    }

    /// <summary>Adds a Plutus V2 script.</summary>
    public TransactionBuilder AddPlutusV2Script(ReadOnlyMemory<byte> script)
    {
        _plutusScripts.Add(PlutusV2Script.Create(script));
        return this;
    }

    /// <summary>Adds a Plutus V2 script from hex.</summary>
    public TransactionBuilder AddPlutusV2Script(string scriptHex)
    {
        _plutusScripts.Add(PlutusV2Script.Create(Convert.FromHexString(scriptHex)));
        return this;
    }

    /// <summary>Adds a Plutus V3 script.</summary>
    public TransactionBuilder AddPlutusV3Script(ReadOnlyMemory<byte> script)
    {
        _plutusScripts.Add(PlutusV3Script.Create(script));
        return this;
    }

    /// <summary>Adds a Plutus V3 script from hex.</summary>
    public TransactionBuilder AddPlutusV3Script(string scriptHex)
    {
        _plutusScripts.Add(PlutusV3Script.Create(Convert.FromHexString(scriptHex)));
        return this;
    }

    /// <summary>Adds Plutus data to the witness set; a script data hash that CalculateFee made is dropped.</summary>
    public TransactionBuilder AddPlutusData(PlutusData data)
    {
        (_plutusData ??= []).Add(data);
        DropMadeScriptDataHash();
        return this;
    }

    /// <summary>
    /// Sets the redeemers directly (manual override).
    /// Prefer using AddInput(InputBuilderResult), AddMint with script, or AddCertificate with script
    /// which auto-populate RedeemerSet. Only use this for pre-built redeemers.
    /// A list is written as a map in the Dijkstra form (<see cref="SetEra"/>) and when the parameters name protocol version 12 or later, with the last entry of a target it repeats; a hash given with <see cref="SetScriptDataHash"/> must then be made from the map.
    /// A script data hash that CalculateFee made is dropped.
    /// </summary>
    public TransactionBuilder SetRedeemers(Redeemers redeemers)
    {
        RedeemersSetByIndex = true;
        return WriteRedeemers(redeemers);
    }

    internal TransactionBuilder WriteRedeemers(Redeemers redeemers)
    {
        Redeemers = redeemers;
        _redeemersRead = RedeemerSet.Stored;
        DropMadeScriptDataHash();
        return this;
    }

    /// <summary>Sets the auxiliary data (replaces any existing); a hash of the old auxiliary data that CalculateFee made is dropped.</summary>
    public TransactionBuilder SetAuxiliaryData(PostAlonzoAuxiliaryDataMap data)
    {
        _auxiliaryData = data;
        _metadata = null;
        _auxDataHash = _compactState.AuxHashMade ? null : _auxDataHash;
        return this;
    }

    /// <summary>Sets the metadata (replaces any existing); a hash of the old auxiliary data that CalculateFee made is dropped.</summary>
    public TransactionBuilder SetMetadata(Metadata metadata)
    {
        _auxiliaryData = PostAlonzoAuxiliaryDataMap.Create(transactionMetadata: metadata);
        _metadata = null;
        _auxDataHash = _compactState.AuxHashMade ? null : _auxDataHash;
        return this;
    }

    /// <summary>Adds a metadata entry under the given label; a hash of the old auxiliary data that CalculateFee made is dropped.</summary>
    public TransactionBuilder AddMetadata(ulong label, TransactionMetadatum value)
    {
        (_metadata ??= [])[label] = value;
        _auxDataHash = _compactState.AuxHashMade ? null : _auxDataHash;
        return this;
    }

    /// <summary>Builds the transaction body. An empty list or map, or a donation of 0, is left out: the ledger cannot decode it.</summary>
    public ConwayTransactionBody BuildBody()
    {
        IntegrateWithdrawals();

        // What is empty is absent: the Conway decoder refuses an empty certificate, withdrawal, mint, collateral, signer, reference input, vote or proposal field
        // and a donation of 0 (cardano-ledger 95b369053f, Conway/TxBody.hs:199-260). The builder keeps what the caller set; only the body leaves it out.
        return ConwayTransactionBody.Create(
            inputs: CborList.Create(_inputs, hasSetTag: true),
            outputs: CborList.Create(_outputs),
            fee: Fee,
            timeToLive: ValidTo,
            certificates: WrapIfAny(_certificates),
            withdrawals: CurrentWithdrawals is { Value.Count: > 0 } ? CurrentWithdrawals : null,
            auxiliaryDataHash: _auxDataHash is { } auxHash ? new Hash32(auxHash) : null,
            validityIntervalStart: ValidFrom,
            mint: Mint is { Value.Count: > 0 } ? Mint : null,
            scriptDataHash: _scriptDataHash is { } dataHash ? new Hash32(dataHash) : null,
            collateral: WrapIfAny(_collateral),
            requiredSigners: WrapIfAny(_requiredSigners),
            networkId: NetworkId,
            collateralReturn: CollateralReturn,
            totalCollateral: TotalCollateral,
            referenceInputs: WrapIfAny(_referenceInputs),
            votingProcedures: Votes is { Value.Count: > 0 } ? Votes : null,
            proposalProcedures: WrapIfAny(_proposals),
            treasuryValue: _treasuryValue,
            donation: Donation is 0 ? null : Donation);
    }

    /// <summary>Builds the witness set in the Conway form. A script or a datum added more than once is written once, where it was first added. An empty list or map is left out: the ledger cannot decode it.</summary>
    /// <exception cref="NotSupportedException">A Plutus V4 script was added: the Conway witness set holds Plutus V1 to V3 scripts only.</exception>
    public PostAlonzoTransactionWitnessSet BuildWitnessSet() => ConwayForm(BuildWitnesses());

    private static PostAlonzoTransactionWitnessSet ConwayForm(DijkstraTransactionWitnessSet witnesses) => witnesses.PlutusV4Scripts is null
        ? PostAlonzoTransactionWitnessSet.Read(witnesses.Raw)
        : throw new NotSupportedException("The Conway witness set and the built-in evaluator take Plutus V1 to V3 scripts only: a transaction with a Plutus V4 script needs SetEra(Era.Dijkstra), "
            + "and the script's units given with UseEvaluator or SetRedeemers.");

    // The Dijkstra witness set is Conway's with key 8, the Plutus V4 scripts: without one, the same bytes.
    internal DijkstraTransactionWitnessSet BuildWitnesses()
    {
        IntegrateRedeemerSet();

        // A Conway node refuses a witness set that holds a Plutus script twice (from protocol version 9) or a native script or a datum twice (from 12).
        // A Plutus script is the same by its language and bytes, a native script or a datum by the bytes it is written as.
        List<ReadOnlyMemory<byte>>? v1 = null, v2 = null, v3 = null, v4 = null;
        foreach (Script script in _plutusScripts)
        {
            int version = script.Version();
            List<ReadOnlyMemory<byte>> written = version switch
            {
                1 => v1 ??= [],
                2 => v2 ??= [],
                3 => v3 ??= [],
                4 => v4 ??= [],
                _ => throw new NotSupportedException($"Unsupported Plutus version {version}.")
            };
            ReadOnlyMemory<byte> bytes = script.Bytes();
            if (!written.Exists(present => present.Span.SequenceEqual(bytes.Span)))
            {
                written.Add(bytes);
            }
        }

        // From protocol version 9 the decoder refuses an empty key, bootstrap, script or datum list and an empty redeemer map (Alonzo/TxWits.hs), so they are absent too.
        return DijkstraTransactionWitnessSet.Create(
            vKeyWitnesses: WrapIfAny(_vkeyWitnesses),
            nativeScripts: WrapIfAny(Once(_nativeScripts)),
            bootstrapWitnesses: WrapIfAny(_bootstrapWitnesses),
            plutusV1Scripts: WrapIfAny(v1),
            plutusDataSet: WrapIfAny(Once(_plutusData)),
            redeemers: Redeemers?.Value is null || !TransactionBuilderExtensions.RedeemerUnits(Redeemers).Any() ? null : Redeemers,
            plutusV2Scripts: WrapIfAny(v2),
            plutusV3Scripts: WrapIfAny(v3),
            plutusV4Scripts: WrapIfAny(v4));
    }

    // Each element once, where it was first added, by the bytes it is written as.
    private static List<T>? Once<T>(List<T>? added) where T : ICborType
    {
        if (added is not { Count: > 1 })
        {
            return added;
        }
        List<T> written = [];
        foreach (T item in added)
        {
            if (!HoldsWritten(written, item))
            {
                written.Add(item);
            }
        }
        return written;
    }

    // Whether the list holds an element written as the same bytes as the item.
    private static bool HoldsWritten<T>(List<T> items, T item) where T : ICborType => WrittenAt(items, item) >= 0;

    // The index of the first element of the list written as the same bytes as the item, or -1.
    private static int WrittenAt<T>(List<T> items, T item) where T : ICborType
    {
        ReadOnlyMemory<byte> bytes = CborSerializer.SerializeToMemory(item);
        return items.FindIndex(present => CborSerializer.SerializeToMemory(present).Span.SequenceEqual(bytes.Span));
    }

    // Whether the list holds an input of the same transaction id and index.
    private static bool HoldsInput(List<TransactionInput> inputs, TransactionInput input) => inputs.Exists(present => TxBuilder.InputComparer.Compare(present, input) == 0);

    // The one refusal of a spending input that the list already holds: AddInput and SetInputs both raise it.
    private static void RefuseRepeat(List<TransactionInput> held, TransactionInput input)
    {
        if (HoldsInput(held, input))
        {
            throw TransactionBuilderExtensions.DuplicateInput(input);
        }
    }

    /// <summary>Builds and returns the complete transaction in the form of <see cref="Era"/>.</summary>
    /// <exception cref="NotSupportedException">A Plutus V4 script was added and the era is Conway, whose witness set holds Plutus V1 to V3 scripts only.</exception>
    /// <exception cref="TransactionRuleException">The era is Dijkstra and a certificate states no deposit (<see cref="TransactionRule.CertificateWithoutDeposit"/>), or a script of the witness set is also the reference script of an output (<see cref="TransactionRule.ScriptAlsoInOutput"/>).</exception>
    /// <exception cref="InvalidOperationException">
    /// A redeemer has 0 memory units and 0 steps, so its script cannot run: call <see cref="TransactionBuilderExtensions.CalculateFee"/>, then <see cref="TransactionBuilderExtensions.Evaluate"/>, then <see cref="TransactionBuilderExtensions.CalculateFee"/> again first: a script runs on the transaction as the builder holds it, which has its change output and fee only after the first call.
    /// Redeemers given with <see cref="SetRedeemers"/> are written as given, but for a list, which can be written as a map (see <see cref="SetRedeemers"/>).
    /// The transaction has redeemers or witness datums and no script data hash, which <see cref="TransactionBuilderExtensions.CalculateFee"/> makes, <see cref="TransactionBuilderExtensions.Evaluate"/> clears when it changes the units, a change to the datums, the redeemers, the inputs, the mint, the withdrawals or the certificates drops when the builder made it, and <see cref="SetScriptDataHash"/> sets; this holds for redeemers given with <see cref="SetRedeemers"/> too.
    /// The transaction has auxiliary data and no auxiliary data hash, which <see cref="TransactionBuilderExtensions.CalculateFee"/> makes and <see cref="AddMetadata"/>, <see cref="SetMetadata"/> and <see cref="SetAuxiliaryData"/> clear; a hash set with <see cref="SetAuxiliaryDataHash"/> is written as given.
    /// </exception>
    public Transaction Build()
    {
        Transaction transaction = BuildInEra();
        if (!RedeemersSetByIndex)
        {
            foreach ((int tag, ulong index, ulong mem, ulong steps) in TransactionBuilderExtensions.RedeemerUnits(Redeemers))
            {
                if (mem == 0 && steps == 0)
                {
                    throw new InvalidOperationException($"Redeemer {ScriptContextBuilder.PurposeNames[tag]}:{index} has 0 memory units and 0 steps, so its script cannot run: "
                        + "call CalculateFee, Evaluate and CalculateFee again before Build (a script runs on the transaction as it stands, which has its change output and fee only after the first CalculateFee), or give the units with SetRedeemers.");
                }
            }
        }
        if (!HasScriptDataHash && (PlutusDataSet is { Count: > 0 } || TransactionBuilderExtensions.RedeemerUnits(Redeemers).Any()))
        {
            throw new InvalidOperationException("The transaction has redeemers or witness datums and no script data hash, which the ledger needs for them: "
                + "call CalculateFee before Build (after Evaluate and the last change to the datums, the redeemers, the inputs, the mint, the withdrawals or the certificates, which clear the hash), or set the hash with SetScriptDataHash.");
        }
        if (_auxDataHash is null && BuildAuxiliaryData() is { })
        {
            throw new InvalidOperationException("The transaction has auxiliary data and no auxiliary data hash, which the ledger needs for it: "
                + "call CalculateFee before Build (after the last change to the metadata, which clears the hash), or set the hash with SetAuxiliaryDataHash.");
        }
        return transaction;
    }

    internal Transaction BuildInEra() => Envelope(BuildBody(), BuildWitnesses());

    // A plain Dijkstra body has Conway's bytes: the same keys, with the required signers as guards of the key hash form. In that form the builder refuses,
    // whatever the parameters say, what the node refuses there: a certificate that states no deposit, and a script of the witness set that an output also holds.
    private Transaction Envelope(ConwayTransactionBody body, DijkstraTransactionWitnessSet witnesses)
    {
        AuxiliaryData? auxiliary = BuildAuxiliaryData() is { } aux ? aux : null;
        return !_compactState.Dijkstra ? PostMaryTransaction.Create(body, ConwayForm(witnesses), true, auxiliary)
            : (TransactionValidator.WithoutDeposit(_certificates) ?? TransactionValidator.ScriptAlsoInOutput(this)) is { } refused ? throw refused
            : DijkstraTransaction.Create(DijkstraTransactionBody.Read(body.Raw), witnesses, auxiliary);
    }

    internal IReadOnlyList<TransactionInput>? CollateralInputs => _collateral;
    internal IReadOnlyList<NativeScript>? NativeScripts => _nativeScripts;
    internal IReadOnlyList<Script> PlutusScripts => _plutusScripts;
    internal VotingProcedures? Votes { get; private set; }
    internal bool RedeemersSetByIndex { get; private set; }
    internal bool HasScriptDataHash => _scriptDataHash is not null;
    private int _draftTaken;
    // Taken by TxBuilder.CompleteAsync before its first write into this builder as a draft; a taken draft is never completed again.
    internal bool DraftTaken => Volatile.Read(ref _draftTaken) != 0;
    // True for the one call that takes the draft; any other call, also one at the same time, gets false.
    internal bool TakeDraft() => Interlocked.Exchange(ref _draftTaken, 1) == 0;

    internal void RejectSignatures(string message = "sign after the fee is set")
    {
        if (_vkeyWitnesses is { Count: > 0 } || _bootstrapWitnesses is { Count: > 0 })
        {
            throw new InvalidOperationException(message);
        }
    }

    internal PostAlonzoAuxiliaryDataMap? BuildAuxiliaryData()
    {
        IntegrateMetadata();
        return _auxiliaryData;
    }

    internal (Transaction Draft, ulong SigningDelta) BuildDraft(WitnessRequirements requirements, int minimumKeys)
    {
        List<VKeyWitness>? keys = _vkeyWitnesses;
        List<BootstrapWitness>? bootstraps = _bootstrapWitnesses;
        int keyCount = keys?.Count ?? 0, bootstrapCount = bootstraps?.Count ?? 0;
        DijkstraTransactionWitnessSet unsigned = BuildWitnesses();
        DijkstraTransactionWitnessSet signed;
        try
        {
            TransactionBuilderExtensions.AddPlaceholders(this, requirements, minimumKeys);
            signed = BuildWitnesses();
        }
        finally
        {
            keys?.RemoveRange(keyCount, keys.Count - keyCount);
            bootstraps?.RemoveRange(bootstrapCount, bootstraps.Count - bootstrapCount);
            _vkeyWitnesses = keys;
            _bootstrapWitnesses = bootstraps;
        }

        ulong delta = checked(DraftSize.EncodedLength(signed) - DraftSize.EncodedLength(unsigned));
        return (Envelope(BuildBody(), unsigned), delta);
    }

    // Called at Build time: IntegrateRedeemerSet, IntegrateWithdrawals and IntegrateMetadata.

    /// <summary>
    /// Builds the redeemers from RedeemerSet when the builder holds none, or when those it built or wrote itself no longer match the set, the inputs,
    /// the mint, the withdrawals or the certificates; redeemers set with SetRedeemers stay as given, but for a list, which is written as a map in the Dijkstra form and from protocol version 12 (see SetRedeemers).
    /// Called by BuildWitnessSet() and available to extension methods.
    /// </summary>
    internal void IntegrateRedeemerSet()
    {
        // The Dijkstra decoder reads redeemers as a map only, and from protocol version 12 the node reads the Conway form with it (cardano-ledger 48bf9494a9, Alonzo/TxWits.hs:566-569).
        // The ledger's list keeps the last entry of a target that it repeats, and so does the map made here.
        if ((_compactState.Dijkstra || ProtocolParams?.ProtocolVersion?.Major >= 12) && Redeemers?.Value is RedeemerList list)
        {
            Redeemers = RedeemerMap.Create(CborMap<RedeemerKey, RedeemerValue>.Create(ScriptContextBuilder.EffectiveListRedeemers(list)
                .Select(entry => KeyValuePair.Create(RedeemerKey.Create(entry.Tag, entry.Index), RedeemerValue.Create(entry.Data, entry.ExUnits)))));
        }
        if (Redeemers is { } written)
        {
            if (RedeemersSetByIndex || _redeemersRead == RedeemerSet.Stored)
            {
                return;
            }
            if (_redeemersRead >= 0)
            {
                RedeemerSet.Keep(this, written);
            }
        }
        else if (!RedeemerSet.HasRedeemers)
        {
            return;
        }

        IntegrateWithdrawals();
        Redeemers = RedeemerSet.Build(this);
        _redeemersRead = RedeemerSet.Stored;
    }

    // Before a change to the inputs, the mint, the withdrawals or the certificates, while the body is still the one the redeemers were written for:
    // the redeemers the builder holds keep their units by purpose, and the next build makes them again; a script data hash the builder made goes.
    private void Retarget()
    {
        if (_redeemersRead >= 0 && !RedeemersSetByIndex && Redeemers is { } written)
        {
            RedeemerSet.Keep(this, written);
        }
        _redeemersRead = -1;
        DropMadeScriptDataHash();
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

    private void AddSignersInternal(KeyHash[] requiredSigners)
    {
        foreach (KeyHash signer in requiredSigners)
        {
            _ = AddRequiredSigner(signer);
        }
    }

    private static CborList<T>? WrapIfAny<T>(List<T>? list) =>
        list is { Count: > 0 } ? CborList.Create(list, hasSetTag: true) : null;

    private static (string TxHash, ulong Index) ParseUtxoRef(string utxoRef)
    {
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
}
