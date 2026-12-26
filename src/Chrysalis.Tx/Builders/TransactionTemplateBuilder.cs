using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Fees;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Utils;
using Chrysalis.Wallet.Models.Enums;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Builders;

/// <summary>
/// Non-generic factory for creating TransactionTemplateBuilder instances.
/// </summary>
public static class TransactionTemplateBuilder
{
    /// <summary>
    /// Creates a new template builder with the given data provider.
    /// </summary>
    /// <typeparam name="T">The transaction parameter type.</typeparam>
    /// <param name="provider">The Cardano data provider.</param>
    /// <returns>A new template builder instance.</returns>
    public static TransactionTemplateBuilder<T> Create<T>(ICardanoDataProvider provider) => new(provider);
}

/// <summary>
/// The high-level builder: a template that builds one transaction for each value of T.
/// </summary>
/// <typeparam name="T">The transaction parameter type.</typeparam>
public sealed class TransactionTemplateBuilder<T>
{
    private readonly ICardanoDataProvider _provider;
    private readonly Dictionary<string, string> _staticParties = [];
    private string? _changeParty;
    private readonly List<InputConfig<T>> _inputConfigs = [];
    private readonly List<ReferenceInputConfig<T>> _referenceInputConfigs = [];
    private readonly List<OutputConfig<T>> _outputConfigs = [];
    private readonly List<MintConfig<T>> _mintConfigs = [];
    private readonly List<WithdrawalConfig<T>> _withdrawalConfigs = [];
    private readonly List<CertificateConfig<T>> _certificateConfigs = [];
    private MetadataConfig<T>? _metadataConfig;
    private readonly List<PreBuildHook<T>> _preBuildHooks = [];
    private readonly List<string> _requiredSigners = [];
    private NativeScriptBuilder<T>? _nativeScriptBuilder;
    private readonly List<TransactionInput> _excludedUtxos = [];
    private ulong? _validFrom;
    private ulong? _validTo;
    private Func<Transaction, IReadOnlyList<ResolvedInput>, CancellationToken, Task<IReadOnlyList<Plutus.VM.Models.EvaluationResult>>>? _evaluator;
    private CoinSelectionStrategy _coinSelectionStrategy = CoinSelectionStrategy.LargestFirst;
    private ulong _feePadding;
    private ulong? _minimumFee;

    internal TransactionTemplateBuilder(ICardanoDataProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _provider = provider;
    }

    // The copy that Build takes, so that a built template never reads the lists and settings this builder gets later.
    private TransactionTemplateBuilder(TransactionTemplateBuilder<T> source)
        : this(source._provider)
    {
        _staticParties = [with(source._staticParties)];
        _changeParty = source._changeParty;
        _inputConfigs = [.. source._inputConfigs];
        _referenceInputConfigs = [.. source._referenceInputConfigs];
        _outputConfigs = [.. source._outputConfigs];
        _mintConfigs = [.. source._mintConfigs];
        _withdrawalConfigs = [.. source._withdrawalConfigs];
        _certificateConfigs = [.. source._certificateConfigs];
        _metadataConfig = source._metadataConfig;
        _preBuildHooks = [.. source._preBuildHooks];
        _requiredSigners = [.. source._requiredSigners];
        _nativeScriptBuilder = source._nativeScriptBuilder;
        _excludedUtxos = [.. source._excludedUtxos];
        _validFrom = source._validFrom;
        _validTo = source._validTo;
        _evaluator = source._evaluator;
        _coinSelectionStrategy = source._coinSelectionStrategy;
        _feePadding = source._feePadding;
        _minimumFee = source._minimumFee;
    }

    /// <summary>
    /// Sets a custom evaluator for computing script execution units.
    /// Use this to delegate evaluation to an external service (e.g., Blockfrost/Ogmios)
    /// instead of using the built-in Plutus VM.
    /// </summary>
    public TransactionTemplateBuilder<T> UseEvaluator(
        Func<Transaction, IReadOnlyList<ResolvedInput>, CancellationToken, Task<IReadOnlyList<Plutus.VM.Models.EvaluationResult>>> evaluator)
    {
        _evaluator = evaluator;
        return this;
    }

    /// <summary>
    /// Sets the coin selection strategy of every selection the template makes.
    /// </summary>
    /// <param name="strategy">The strategy to select inputs by.</param>
    public TransactionTemplateBuilder<T> UseCoinSelector(CoinSelectionStrategy strategy)
    {
        _coinSelectionStrategy = strategy;
        return this;
    }

    /// <summary>
    /// Adds a padding to every fee the template calculates.
    /// </summary>
    /// <param name="padding">The padding in lovelace.</param>
    public TransactionTemplateBuilder<T> SetFeePadding(ulong padding)
    {
        _feePadding = padding;
        return this;
    }

    /// <summary>
    /// Sets a floor under the fee.
    /// </summary>
    /// <param name="minFee">The least fee in lovelace.</param>
    public TransactionTemplateBuilder<T> SetMinimumFee(ulong minFee)
    {
        _minimumFee = minFee;
        return this;
    }

    /// <summary>
    /// Adds a pre-build hook for custom transaction modifications.
    /// The template's generated redeemers are built after every hook, against the inputs, reference inputs, mint and withdrawals the hooks leave.
    /// An output with an Id and an AssociatedInputId is found again after each hook, where the hook put it or, if the hook wrote it anew, by its bytes; one a hook changes where it stands, leaving as many outputs, keeps its index, and one a hook removes fails the build.
    /// </summary>
    /// <param name="preBuildHook">The hook to execute before building.</param>
    public TransactionTemplateBuilder<T> AddPreBuildHook(PreBuildHook<T> preBuildHook)
    {
        ArgumentNullException.ThrowIfNull(preBuildHook);
        _preBuildHooks.Add(preBuildHook);
        return this;
    }

    /// <summary>
    /// Adds an input configuration to the template.
    /// </summary>
    /// <param name="config">The input configuration delegate.</param>
    public TransactionTemplateBuilder<T> AddInput(InputConfig<T> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _inputConfigs.Add(config);
        return this;
    }

    /// <summary>
    /// Adds a reference input configuration to the template.
    /// </summary>
    /// <param name="config">The reference input configuration delegate.</param>
    public TransactionTemplateBuilder<T> AddReferenceInput(ReferenceInputConfig<T> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _referenceInputConfigs.Add(config);
        return this;
    }

    /// <summary>
    /// Adds an output configuration to the template.
    /// </summary>
    /// <param name="config">The output configuration delegate.</param>
    public TransactionTemplateBuilder<T> AddOutput(OutputConfig<T> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _outputConfigs.Add(config);
        return this;
    }

    /// <summary>
    /// Sets the template's metadata configuration, replacing any set before.
    /// </summary>
    /// <param name="config">The metadata configuration delegate.</param>
    public TransactionTemplateBuilder<T> SetMetadata(MetadataConfig<T> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _metadataConfig = config;
        return this;
    }

    /// <summary>
    /// Adds a mint configuration to the template.
    /// </summary>
    /// <param name="config">The mint configuration delegate.</param>
    public TransactionTemplateBuilder<T> AddMint(MintConfig<T> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _mintConfigs.Add(config);
        return this;
    }

    /// <summary>
    /// Adds a withdrawal configuration to the template.
    /// </summary>
    /// <param name="config">The withdrawal configuration delegate.</param>
    public TransactionTemplateBuilder<T> AddWithdrawal(WithdrawalConfig<T> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _withdrawalConfigs.Add(config);
        return this;
    }

    /// <summary>
    /// Adds a certificate configuration to the template.
    /// Script-witnessed certificates use reference inputs for the script (no inline embedding).
    /// </summary>
    /// <param name="config">The certificate configuration delegate.</param>
    public TransactionTemplateBuilder<T> AddCertificate(CertificateConfig<T> config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _certificateConfigs.Add(config);
        return this;
    }

    /// <summary>
    /// Sets the template's native script builder, replacing any set before.
    /// </summary>
    /// <param name="nativeScriptBuilder">The native script builder delegate.</param>
    public TransactionTemplateBuilder<T> SetNativeScript(NativeScriptBuilder<T> nativeScriptBuilder)
    {
        ArgumentNullException.ThrowIfNull(nativeScriptBuilder);
        _nativeScriptBuilder = nativeScriptBuilder;
        return this;
    }

    /// <summary>
    /// Adds a required signer party identifier.
    /// The build throws <see cref="InvalidOperationException"/> when the party is at a script address, which holds no key to sign.
    /// </summary>
    /// <param name="signer">The party identifier for the required signer.</param>
    public TransactionTemplateBuilder<T> AddRequiredSigner(string signer)
    {
        ArgumentNullException.ThrowIfNull(signer);
        _requiredSigners.Add(signer);
        return this;
    }

    /// <summary>
    /// Sets the validity start slot.
    /// </summary>
    /// <param name="slot">The start slot number.</param>
    public TransactionTemplateBuilder<T> SetValidFrom(ulong slot)
    {
        _validFrom = slot;
        return this;
    }

    /// <summary>
    /// Sets the validity end slot (TTL).
    /// </summary>
    /// <param name="slot">The end slot number.</param>
    public TransactionTemplateBuilder<T> SetValidTo(ulong slot)
    {
        _validTo = slot;
        return this;
    }

    /// <summary>
    /// Adds a static party mapping with optional change designation. Adding a party again with another address and no flag replaces the party, not the change: the change stays with the address that claimed it, except when the party is "change" itself, which is the change address and so moves.
    /// </summary>
    /// <param name="partyIdent">The party identifier.</param>
    /// <param name="party">The Bech32 address.</param>
    /// <param name="isChange">Whether this party receives change.</param>
    public TransactionTemplateBuilder<T> AddStaticParty(string partyIdent, string party, bool isChange = false)
    {
        ArgumentNullException.ThrowIfNull(partyIdent);
        ArgumentNullException.ThrowIfNull(party);

        if (isChange)
        {
            _ = SetChangeAddress(party);
            _changeParty = partyIdent;
        }
        else if (partyIdent == "change" || partyIdent == _changeParty)
        {
            _changeParty = null;
        }
        _staticParties[partyIdent] = party;
        return this;
    }

    /// <summary>
    /// Sets the change address directly, as the party "change". AddStaticParty with isChange does the same for the party it adds.
    /// </summary>
    public TransactionTemplateBuilder<T> SetChangeAddress(string bech32Address)
    {
        ArgumentNullException.ThrowIfNull(bech32Address);
        _staticParties["change"] = bech32Address;
        _changeParty = null;
        return this;
    }

    /// <summary>
    /// Excludes a specific UTxO from coin selection, and from the collateral of a script transaction unless the template itself spends it. Use this to reserve UTxOs
    /// that should not be consumed by automatic coin selection (e.g., boot UTxOs
    /// needed by future transactions).
    /// </summary>
    /// <param name="utxoRef">The transaction outref to exclude.</param>
    public TransactionTemplateBuilder<T> ExcludeUtxo(TransactionInput utxoRef)
    {
        _excludedUtxos.Add(utxoRef);
        return this;
    }

    private async Task<Transaction> EvaluateTemplate(T param, bool eval, CancellationToken cancellationToken)
    {
        BuildRun run = new();
        while (true)
        {
            (int, int) before = run.Progress;
            if (await Attempt(param, eval, run, cancellationToken).ConfigureAwait(false) is { } tx)
            {
                return tx;
            }
            if (run.Progress.CompareTo(before) <= 0)
            {
                throw TransactionBuilderExtensions.DidNotSettle(run.Finalizer?.EarlierFee, run.Finalizer?.LaterFee);
            }
        }
    }

    private async Task<Transaction?> Attempt(T param, bool eval, BuildRun run, CancellationToken cancellationToken)
    {
        BuildContext context = new()
        {
            TxBuilder = TransactionBuilder.Create(run.ProtocolParams ??= await _provider.GetParametersAsync(cancellationToken).ConfigureAwait(false))
        };

        Dictionary<string, string> parties = ResolveParties(param);

        if (_validFrom is { } validFrom)
        {
            _ = context.TxBuilder.SetValidFrom(validFrom);
        }

        if (_validTo is { } validTo)
        {
            _ = context.TxBuilder.SetValidTo(validTo);
        }

        if (!parties.TryGetValue("change", out string? changeAddrBech32))
        {
            throw new InvalidOperationException("Change address not configured. Call SetChangeAddress() or add a party with isChange: true.");
        }
        WalletAddress changeAddress = WalletAddress.FromBech32(changeAddrBech32);

        context.AssociationsByInputId["fee"] = [];

        ProcessInputs(param, context);
        ProcessMints(param, context);

        const ulong feeBuffer = 5_000_000;
        ProcessOutputs(param, context, parties);
        ProcessWithdrawals(param, context, parties);

        (List<ResolvedInput> utxos, List<ResolvedInput> allUtxos) = run.Utxos ??= await GetAllUtxos(parties, context, cancellationToken).ConfigureAwait(false);

        SortedDictionary<TransactionInput, ResolvedInput> utxoLookup = [with(TxBuilder.InputComparer)];
        foreach (ResolvedInput utxo in allUtxos)
        {
            utxoLookup[utxo.Outref] = utxo;
        }
        List<ResolvedInput> specifiedInputsUtxos = GetSpecifiedInputsUtxos(context.SpecifiedInputs, utxoLookup);

        SortedSet<TransactionInput> excludedOutRefs = [with(TxBuilder.InputComparer), .. context.SpecifiedInputs.Concat(_excludedUtxos).Concat(context.ReferenceInputs)];
        SortedSet<TransactionInput> seen = [with(TxBuilder.InputComparer)];
        List<ResolvedInput> pool = [.. utxos.Where(utxo => seen.Add(utxo.Outref) && !run.Reserved.Contains(utxo) && !excludedOutRefs.Contains(utxo.Outref))];

        // An estimate the wallet cannot meet is not a verdict. Balance sees the later terms.
        List<ResolvedInput> selected = run.Selected ??= TxBuilder.Choose(pool,
            TransactionBuilderExtensions.Shortfall(context.TxBuilder, specifiedInputsUtxos, feeBuffer) ?? Lovelace.Create(0),
            orLargest: specifiedInputsUtxos.Count == 0, strategy: _coinSelectionStrategy);

        // Template certificates join the body before the hooks; the redeemers follow the hooks.
        AddCertificates(param, context);

        // The pool the collateral is chosen from, which TrySelectCollateral orders again: the selected inputs and, for a script
        // transaction, the other UTxOs of the payers, less those that ExcludeUtxo keeps out of every selection.
        List<ResolvedInput> prioritizedInputsForCollateral = [.. selected];

        SortedSet<TransactionInput> selectedInputIds = [with(TxBuilder.InputComparer), .. selected.Select(i => i.Outref)];
        if (context.IsSmartContractTx)
        {
            // Add remaining UTXOs that were not selected
            SortedSet<TransactionInput> excludedUtxos = [with(TxBuilder.InputComparer), .. _excludedUtxos];
            IOrderedEnumerable<ResolvedInput> remainingUtxos = utxos
                .Where(u => !selectedInputIds.Contains(u.Outref) && !excludedUtxos.Contains(u.Outref))
                .OrderByDescending(u => u.Output.Amount.Lovelace);

            prioritizedInputsForCollateral.AddRange(remainingUtxos);
        }

        // Add coin-selected inputs (change output built by Finalize)
        foreach (ResolvedInput consumedInput in selected)
        {
            utxoLookup[consumedInput.Outref] = consumedInput;
            _ = context.TxBuilder.AddInput(consumedInput.Outref);
        }

        List<TransactionInput> sortedInputs = [.. context.TxBuilder.Inputs
            .OrderBy(e => e.TransactionId)
            .ThenBy(e => e.Index)];
        _ = context.TxBuilder.ReplaceInputs(sortedInputs);

        if (context.TxBuilder.ReferenceInputs != null)
        {
            List<TransactionInput> sortedRefInputs = [.. context.TxBuilder.ReferenceInputs
                .OrderBy(e => e.TransactionId)
                .ThenBy(e => e.Index)];

            _ = context.TxBuilder.SetReferenceInputs(sortedRefInputs);
        }

        if (_requiredSigners.Count > 0)
        {
            foreach (string signer in _requiredSigners)
            {
                WalletAddress address = WalletAddress.FromBech32(parties[signer]);
                if (address.Type is AddressType.ScriptPaymentWithDelegation or AddressType.ScriptPaymentWithScriptDelegation or AddressType.ScriptPaymentWithPointerDelegation or AddressType.EnterpriseScriptPayment)
                {
                    throw new InvalidOperationException($"The required signer \"{signer}\" is at a script address, which holds no key to sign.");
                }

                _ = context.TxBuilder.AddRequiredSigner(new KeyHash(address.GetPaymentKeyHash()!));
            }
        }

        if (_metadataConfig is not null)
        {
            Metadata metadata = _metadataConfig(param);
            _ = context.TxBuilder.SetMetadata(metadata);
        }

        if (_nativeScriptBuilder is not null)
        {
            NativeScript nativeScript = _nativeScriptBuilder(param);
            _ = context.TxBuilder.AddNativeScript(nativeScript);
        }

        foreach (PreBuildHook<T> hook in _preBuildHooks)
        {
            // Each hook reads the body the hooks before it left.
            Dictionary<string, int> inputIdToOrderedIndex = GetInputIdToOrderedIndex(context.InputsById, CreateInputLookup([.. context.TxBuilder.Inputs.Order(TxBuilder.InputComparer)]));
            Dictionary<string, (ulong inputIndex, Dictionary<string, int> outputIndices)> stringIndexedAssociations = GetIndexedAssociations(context.AssociationsByInputId, inputIdToOrderedIndex);
            Dictionary<string, int> refInputIdToOrderedIndex = GetInputIdToOrderedIndex(context.ReferenceInputsById, CreateInputLookup([.. (context.TxBuilder.ReferenceInputs ?? []).Order(TxBuilder.InputComparer)]));
            InputOutputMapping mapping = new();

            foreach ((string inputId, int index) in inputIdToOrderedIndex)
            {
                mapping.AddInput(inputId, (ulong)index);
            }

            foreach ((string refInputId, int refInputIndex) in refInputIdToOrderedIndex)
            {
                mapping.AddReferenceInput(refInputId, (ulong)refInputIndex);
            }

            foreach ((string inputId, (ulong inputIndex, Dictionary<string, int> outputIndices) outputsDict) in stringIndexedAssociations)
            {
                foreach ((string outputId, int outputIndex) in outputsDict.outputIndices)
                {
                    mapping.AddOutput(inputId, outputId, (ulong)outputIndex);
                }
            }

            List<TransactionOutput> outputs = [.. context.TxBuilder.Outputs];
            hook(context.TxBuilder, mapping, param);
            FindNamedOutputs(context, outputs);
        }

        // Pre-build hooks can add references directly to the builder.
        List<ResolvedInput> reserved = [.. pool.Where(utxo => (context.TxBuilder.ReferenceInputs ?? [])
            .Any(reference => TxBuilder.InputComparer.Compare(reference, utxo.Outref) == 0))];
        run.Reserved.UnionWith(reserved);
        if (selected.Any(run.Reserved.Contains))
        {
            run.Selected = null;
            return null;
        }
        // A script that only a pre-build hook brings finds collateral as a config's does, in the payers' other UTxOs, less those that ExcludeUtxo or a reference input keeps out.
        if (!context.IsSmartContractTx && (context.TxBuilder.Redeemers is { } || context.TxBuilder.RedeemerSet.HasRedeemers))
        {
            SortedSet<TransactionInput> keptOut = [with(TxBuilder.InputComparer), .. selectedInputIds, .. _excludedUtxos, .. context.TxBuilder.ReferenceInputs ?? []];
            prioritizedInputsForCollateral.AddRange(utxos.Where(utxo => !keptOut.Contains(utxo.Outref)));
        }
        // Hooks can also change the spending set. Price exactly the inputs the body will carry.
        List<ResolvedInput> spending = [with(context.TxBuilder.Inputs.Count)];
        SortedSet<TransactionInput> spendingOutrefs = [with(TxBuilder.InputComparer)];
        foreach (TransactionInput input in context.TxBuilder.Inputs)
        {
            if (!spendingOutrefs.Add(input))
            {
                throw TransactionBuilderExtensions.DuplicateInput(input);
            }
            spending.Add(utxoLookup.TryGetValue(input, out ResolvedInput? resolved)
                ? resolved : TransactionBuilderExtensions.Resolve(input, allUtxos));
        }

        // The generated redeemers are built from the body the hooks left. A list a hook set stands as it is.
        if (context.IsSmartContractTx)
        {
            BuildRedeemers(context, param, parties, spending);
            if (context.Redeemers.Count > 0 && context.TxBuilder.Redeemers is not RedeemerList)
            {
                _ = context.TxBuilder.WriteRedeemers(RedeemerMap.Create(CborMap<RedeemerKey, RedeemerValue>.Create(context.Redeemers)));
            }
        }

        // The hash covers the metadata that the hooks and the redeemer builders leave.
        _ = context.TxBuilder.ComputeAndSetAuxDataHash();

        // Keep the template's picks in each retry, but let hooks add their own inputs again.
        List<ResolvedInput> retryPool = [.. pool.Except(reserved).Where(utxo => !spendingOutrefs.Contains(utxo.Outref) || selectedInputIds.Contains(utxo.Outref))];
        List<ResolvedInput> spare = [.. retryPool.Except(selected)];

        // Finalize prices this attempt, or removes the inputs it needs from spare.
        TxBuilder finalizer = run.Finalizer ??= new TxBuilder(_provider).SetChangeAddress(changeAddrBech32);
        finalizer.AddRegisteredPools(context.UpdatedPools);
        if (_evaluator is not null)
        {
            _ = finalizer.UseEvaluator(_evaluator);
        }
        _ = finalizer.UseCoinSelector(_coinSelectionStrategy).SetFeePadding(_feePadding);
        if (_minimumFee is { } minimumFee)
        {
            _ = finalizer.SetMinimumFee(minimumFee);
        }
        Transaction? result = await finalizer.Finalize(context.TxBuilder, changeAddrBech32, spending, allUtxos,
            prioritizedInputsForCollateral, spare, eval, cancellationToken).ConfigureAwait(false);
        if (!result.HasValue)
        {
            run.Selected = [.. retryPool.Except(spare)];
        }
        return result;
    }

    /// <summary>
    /// Builds the transaction template into an executable delegate.
    /// The template runs on a copy of this builder that <c>Build</c> takes: it holds the configs, hooks, parties and settings set before <c>Build</c>, and a later call on the builder reaches only the templates built after that call.
    /// If what is left over is ADA alone, too little for a change output on top of the fee, and no further UTxO can be added, the change output is left out and all of it is paid as fee.
    /// A change with more tokens than one output may hold (the protocol's maximum value size) is split over several outputs at the change address, each with at least its minimum coin.
    /// </summary>
    /// <param name="eval">Whether to evaluate Plutus scripts.</param>
    /// <returns>A delegate that builds transactions from parameters.</returns>
    public TransactionTemplate<T> Build(bool eval = true)
    {
        TransactionTemplateBuilder<T> built = new(this);
        return async (param, cancellationToken) => await built.EvaluateTemplate(param, eval, cancellationToken).ConfigureAwait(false);
    }

    private Dictionary<string, string> ResolveParties(T param)
    {
        Dictionary<string, (string address, bool isChange)> additionalParties = param is ITransactionParameters parameters
            ? parameters.Parties ?? []
            : [];
        return MergeParties(_staticParties, _changeParty, additionalParties);
    }

    private static SortedDictionary<TransactionInput, int> CreateInputLookup(List<TransactionInput> sortedInputs)
    {
        SortedDictionary<TransactionInput, int> inputLookup = [with(TxBuilder.InputComparer)];

        for (int i = 0; i < sortedInputs.Count; i++)
        {
            inputLookup[sortedInputs[i]] = i;
        }

        return inputLookup;
    }

    private async Task<(List<ResolvedInput> payerUtxos, List<ResolvedInput> allUtxos)> GetAllUtxos(
    Dictionary<string, string> parties,
    BuildContext context,
    CancellationToken cancellationToken)
    {
        // Collect all unique addresses that need UTxO fetching
        HashSet<string> addressesToFetch = [parties["change"]!];

        foreach (string address in context.InputAddresses.Distinct())
        {
            if (parties.TryGetValue(address, out string? resolvedAddress))
            {
                _ = addressesToFetch.Add(resolvedAddress);
            }
        }

        // Single batched call instead of multiple sequential calls; a copy of the list, since the UTxOs below are added to it, not to the provider's own
        List<ResolvedInput> allUtxos = addressesToFetch.Count > 0
            ? [.. await _provider.GetUtxosAsync([.. addressesToFetch], cancellationToken).ConfigureAwait(false)]
            : [];

        // Add pre-resolved UTxOs (from InputOptions.Utxo / ReferenceInputOptions.Utxo)
        allUtxos.AddRange(context.PreResolvedUtxos);

        // Fetch unresolved outrefs (UtxoRef without From or Utxo)
        foreach (TransactionInput outRef in context.UnresolvedOutRefs)
        {
            ResolvedInput resolved = await _provider.GetUtxoByOutRefAsync(outRef.TransactionId, outRef.Index, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"UTxO not found: {outRef.TransactionId}#{outRef.Index}. The UTxO may have been spent or the provider may not have indexed it yet.");
            allUtxos.Add(resolved);
        }

        // The parties that inputs name without a UTxO pay; the change party pays only when no input names one.
        byte[][] payers = [.. (context.Payers.Count > 0 ? context.Payers : ["change"]).Select(payer => WalletAddress.FromBech32(parties[payer]).BytesNoCopy)];
        List<ResolvedInput> payerUtxos = [.. allUtxos.Where(utxo => payers.Any(payer => utxo.Output.Address.Span.SequenceEqual(payer)))];
        return (payerUtxos, allUtxos);
    }

    // Template certificates join the body before the hooks, so a hook's own certificates follow them. Each redeemer goes to
    // RedeemerSet, as a hook's does, which joins the map, if there is one, once the hooks have run.
    // The operator of a pool update (UpdatesRegisteredPool) is kept, so that the balance takes no deposit for it.
    private void AddCertificates(T param, BuildContext context)
    {
        foreach (CertificateConfig<T> config in _certificateConfigs)
        {
            CertificateOptions<T> certOptions = new();
            config(certOptions, param);

            if (certOptions.Certificate is { } certificate)
            {
                _ = context.TxBuilder.AddCertificate(certificate);
                int certIndex = context.TxBuilder.CertificatesList!.Count - 1;

                if (certOptions.RedeemerData is { } redeemer)
                {
                    context.IsSmartContractTx = true;
                    _ = context.TxBuilder.RedeemerSet.AddCert(certIndex, redeemer);
                }

                if (certOptions.UpdatesRegisteredPool && CertificateCredential.Pool(certificate) is { } pool)
                {
                    _ = context.UpdatedPools.Add(pool.Operator);
                }
            }
        }
    }

    // Builds the redeemers from the body the hooks left: every index below is read from it, and the callbacks see its inputs.
    private void BuildRedeemers(BuildContext buildContext, T param, Dictionary<string, string> parties, List<ResolvedInput> spending)
    {
        buildContext.TxBuilder.IntegrateWithdrawals();
        List<TransactionInput> sortedInputs = [.. buildContext.TxBuilder.Inputs.Order(TxBuilder.InputComparer)];
        SortedDictionary<TransactionInput, int> inputsNow = CreateInputLookup(sortedInputs);
        Dictionary<string, int> inputIdToIndex = GetInputIdToOrderedIndex(buildContext.InputsById, inputsNow);

        InputOutputMapping mapping = new();
        mapping.SetResolvedInputs(spending);
        foreach ((string inputId, int inputIndex) in inputIdToIndex)
        {
            mapping.AddInput(inputId, (ulong)inputIndex);
        }

        foreach ((string refInputId, int refInputIndex) in GetInputIdToOrderedIndex(buildContext.ReferenceInputsById, CreateInputLookup([.. (buildContext.TxBuilder.ReferenceInputs ?? []).Order(TxBuilder.InputComparer)])))
        {
            mapping.AddReferenceInput(refInputId, (ulong)refInputIndex);
        }

        // Finalize takes out a change a hook marked, with the outputs before it that hold the rest of a split change, and adds the template's own last: an output after it stands one place earlier in the transaction for each output taken out.
        int marked = buildContext.TxBuilder.ChangeOutputIndex ?? int.MaxValue;
        int takenOut = 1 + buildContext.TxBuilder.ChangeParts;

        // An Id whose input a hook removed passes on no outputs; "fee" names outputs tied to no input.
        foreach ((string inputId, Dictionary<string, int> outputsDict) in buildContext.AssociationsByInputId.Where(association => association.Key == "fee" || inputIdToIndex.ContainsKey(association.Key)))
        {
            foreach ((string outputId, int outputIndex) in outputsDict)
            {
                mapping.AddOutput(inputId, outputId, (ulong)(outputIndex > marked ? outputIndex - takenOut : outputIndex));
            }
        }

        foreach (InputConfig<T> config in _inputConfigs)
        {
            InputOptions<T> inputOptions = new();
            config(inputOptions, param);

            // An input the template placed, by Id or by UTxO reference, and a hook removed has no spend purpose: name it, whether its redeemer is a builder or a map. An Id the template never placed keeps the missing-key error.
            if ((inputOptions.Redeemer is not null || inputOptions.RedeemerBuilder is not null)
                && (inputOptions.UtxoRef ?? inputOptions.Utxo?.Outref) is { } placed && !inputsNow.ContainsKey(placed))
            {
                string input = InputName(inputOptions);
                throw new InvalidOperationException($"A pre-build hook removed the spending input {input}, which has a spend redeemer {(inputOptions.RedeemerBuilder is null ? "map" : "builder")}.");
            }

            CopyRedeemers(inputOptions.Redeemer, buildContext.Redeemers);

            if (inputOptions.RedeemerBuilder != null)
            {
                // Without an Id (null or "") the redeemer points at the input the config places, at its own place among the body's inputs.
                ulong inputIndex = string.IsNullOrEmpty(inputOptions.Id)
                    ? (ulong)inputsNow[inputOptions.UtxoRef ?? inputOptions.Utxo?.Outref
                        ?? throw new InvalidOperationException("An input config has a redeemer builder but places no input: set Utxo or UtxoRef.")]
                    : (ulong)inputIdToIndex[inputOptions.Id];
                Redeemer<ICborType> redeemerObj = inputOptions.RedeemerBuilder(mapping, param, buildContext.TxBuilder);

                if (redeemerObj != null)
                {
                    // An input's redeemer is a spend redeemer: another tag is refused, not written under that tag at the input's place.
                    if (redeemerObj.Tag != RedeemerTag.Spend)
                    {
                        throw new InvalidOperationException($"The redeemer builder of the spending input {InputName(inputOptions)} returned a {redeemerObj.Tag} redeemer; an input's redeemer has the Spend tag.");
                    }

                    ProcessRedeemer(buildContext, redeemerObj, inputIndex);
                }
            }
        }

        // A withdrawal redeemer points at its account's place among the body's withdrawals, in the
        // ledger's order (script accounts first), as TxBuilder and the script context count it.
        Dictionary<string, int> withdrawalIndices = TxBuilder.RedeemerIndices(
            buildContext.TxBuilder.CurrentWithdrawals is { } withdrawals ? withdrawals.Value.Select(kv => kv.Key.Value) : [],
            RewardAccountComparer.Instance, static account => Convert.ToHexString(account.Span));
        foreach (WithdrawalConfig<T> config in _withdrawalConfigs)
        {
            WithdrawalOptions<T> withdrawalOptions = new() { From = "", Amount = 0 };
            config(withdrawalOptions, param);

            string? accountHex = withdrawalOptions.From.Length != 0 && parties.TryGetValue(withdrawalOptions.From, out string? account)
                ? Convert.ToHexString(WalletAddress.FromBech32(account).BytesNoCopy) : null;

            // An account the template withdrew from and a hook removed has no withdrawal purpose: a redeemer map for it is stale. Name its party.
            if (withdrawalOptions.Redeemer is not null && accountHex is not null && !withdrawalIndices.ContainsKey(accountHex))
            {
                throw new InvalidOperationException($"A pre-build hook removed the withdrawal account of party \"{withdrawalOptions.From}\", which has a withdrawal redeemer map.");
            }

            CopyRedeemers(withdrawalOptions.Redeemer, buildContext.Redeemers);

            if (withdrawalOptions.RedeemerBuilder != null && accountHex is not null && withdrawalIndices.TryGetValue(accountHex, out int index))
            {
                Redeemer<ICborType> redeemerObj = withdrawalOptions.RedeemerBuilder(mapping, param, buildContext.TxBuilder);

                if (redeemerObj != null)
                {
                    ProcessRedeemer(buildContext, redeemerObj, (ulong)index);
                }
            }
        }

        // A mint redeemer points at its policy's place in the mint, in byte order.
        Dictionary<string, int> mintIndices = TxBuilder.RedeemerIndices(
            buildContext.TxBuilder.Mint is { } minted ? minted.Value.Select(kv => kv.Key) : [], Comparer<PolicyId>.Default, static policy => policy.ToString());
        foreach (MintConfig<T> config in _mintConfigs)
        {
            MintOptions<T> mintOptions = new() { Assets = [] };
            config(mintOptions, param);

            // The mint holds nothing under a policy with a mint redeemer map when a pre-build hook removed it or its quantities add up to 0: name the policy.
            if (mintOptions.Redeemer is not null && mintOptions.Assets.Count > 0 && mintOptions.Policy is { } removed && !mintIndices.ContainsKey(removed.ToString()))
            {
                throw new InvalidOperationException($"The mint holds nothing under the policy \"{Convert.ToHexString(removed.AsSpan())}\", which has a mint redeemer map: a pre-build hook removed it, or its quantities add up to 0.");
            }

            CopyRedeemers(mintOptions.Redeemer, buildContext.Redeemers);

            if (mintOptions.RedeemerBuilder != null && mintOptions.Policy is { } policy && mintIndices.TryGetValue(policy.ToString(), out int mintIndex))
            {
                Redeemer<ICborType> redeemer = mintOptions.RedeemerBuilder(mapping, param, buildContext.TxBuilder);

                if (redeemer != null)
                {
                    ProcessRedeemer(buildContext, redeemer, (ulong)mintIndex);
                }
            }
        }

        // The redeemers RedeemerSet holds, those of the template's certificates and those a pre-build hook added, join the map when
        // there is one, generated or set by a hook (even an empty one), never over an entry of a config; else they stay in RedeemerSet,
        // which builds them itself. A map a hook set is copied last: its entry wins on a shared key.
        RedeemerMap? hooked = buildContext.TxBuilder.Redeemers is RedeemerMap map ? map : null;
        if ((buildContext.Redeemers.Count > 0 || hooked is not null) && buildContext.TxBuilder.RedeemerSet.Build(buildContext.TxBuilder) is RedeemerMap held)
        {
            foreach ((RedeemerKey key, RedeemerValue value) in held.Value)
            {
                _ = buildContext.Redeemers.TryAdd(key, value);
            }
        }

        CopyRedeemers(hooked, buildContext.Redeemers);
    }

    private static void ProcessRedeemer(BuildContext buildContext, Redeemer<ICborType> redeemer, ulong index)
    {
        RedeemerKey key = RedeemerKey.Create((int)redeemer.Tag, index);

        RedeemerValue value = RedeemerValue.Create(TxBuilder.ToPlutusData(redeemer.Data), redeemer.ExUnits);

        buildContext.Redeemers[key] = value;
    }

    // An input config's input as a message names it: by its Id, else by the UTxO reference it places.
    private static string InputName(InputOptions<T> options) =>
        string.IsNullOrEmpty(options.Id) && (options.UtxoRef ?? options.Utxo?.Outref) is { } placed
            ? $"{placed.TransactionId}#{placed.Index}"
            : $"\"{options.Id}\"";

    private void ProcessInputs(T param, BuildContext context)
    {
        foreach (InputConfig<T> config in _inputConfigs)
        {
            InputOptions<T> inputOptions = new();
            config(inputOptions, param);

            if (inputOptions.Id == "fee")
            {
                throw new InvalidOperationException("The input Id \"fee\" is the template's own, for outputs tied to no input; give the input another Id.");
            }

            // Resolve UtxoRef from Utxo if provided directly
            if (inputOptions.Utxo is not null)
            {
                inputOptions.UtxoRef ??= inputOptions.Utxo.Outref;
                context.PreResolvedUtxos.Add(inputOptions.Utxo);
            }

            if (!string.IsNullOrEmpty(inputOptions.Id) && inputOptions.UtxoRef != null)
            {
                if (!context.InputsById.TryAdd(inputOptions.Id, inputOptions.UtxoRef.Value))
                {
                    throw new InvalidOperationException($"The input Id \"{inputOptions.Id}\" is used by more than one input config; give each input its own Id.");
                }
                context.AssociationsByInputId[inputOptions.Id] = [];
            }

            if (inputOptions.UtxoRef is not null)
            {
                context.SpecifiedInputs.Add(inputOptions.UtxoRef.Value);
                _ = context.TxBuilder.AppendInput(inputOptions.UtxoRef.Value);
            }

            if (inputOptions.Redeemer is not null || inputOptions.RedeemerBuilder is not null)
            {
                context.IsSmartContractTx = true;
            }

            if (inputOptions.From is not null)
            {
                context.InputAddresses.Add(inputOptions.From);
                if (inputOptions.UtxoRef is null)
                {
                    // With neither Utxo nor UtxoRef, From names who pays.
                    context.Payers.Add(inputOptions.From);
                }
            }
            else if (inputOptions.UtxoRef is not null && inputOptions.Utxo is null)
            {
                // No address and no pre-resolved UTxO — will need provider fetch by outref
                context.UnresolvedOutRefs.Add(inputOptions.UtxoRef.Value);
            }
        }

        foreach (ReferenceInputConfig<T> config in _referenceInputConfigs)
        {
            ReferenceInputOptions referenceInputOptions = new();
            config(referenceInputOptions, param);

            // Resolve UtxoRef from Utxo if provided directly
            if (referenceInputOptions.Utxo is not null)
            {
                referenceInputOptions.UtxoRef ??= referenceInputOptions.Utxo.Outref;
                context.PreResolvedUtxos.Add(referenceInputOptions.Utxo);
            }

            if (referenceInputOptions.UtxoRef is not null)
            {
                if (!string.IsNullOrEmpty(referenceInputOptions.Id) && !context.ReferenceInputsById.TryAdd(referenceInputOptions.Id, referenceInputOptions.UtxoRef.Value))
                {
                    throw new InvalidOperationException($"The reference input Id \"{referenceInputOptions.Id}\" is used by more than one reference input config; give each reference input its own Id.");
                }
                if (referenceInputOptions.From is not null)
                {
                    context.InputAddresses.Add(referenceInputOptions.From);
                }
                else if (referenceInputOptions.Utxo is null)
                {
                    context.UnresolvedOutRefs.Add(referenceInputOptions.UtxoRef.Value);
                }
                context.ReferenceInputs.Add(referenceInputOptions.UtxoRef.Value);
                _ = context.TxBuilder.AddReferenceInput(referenceInputOptions.UtxoRef.Value);
            }
        }

    }

    private void ProcessMints(T param, BuildContext context)
    {
        foreach (MintConfig<T> config in _mintConfigs)
        {
            MintOptions<T> mintOptions = new() { Assets = [] };
            config(mintOptions, param);

            if (mintOptions.RedeemerBuilder != null || mintOptions.Redeemer is not null)
            {
                context.IsSmartContractTx = true;
            }

            foreach ((string assetName, long amount) in mintOptions.Assets)
            {
                PolicyId policy = mintOptions.Policy ?? throw new InvalidOperationException("A mint option has assets but no policy: set MintOptions.Policy.");
                _ = context.TxBuilder.AddMint(MultiAssetMint.Create(CborMap<PolicyId, TokenBundleMint>.Create([new(
                    policy,
                    TokenBundleMint.Create(CborMap<ReadOnlyMemory<byte>, long>.Create([new(Convert.FromHexString(assetName), amount)])))])));
            }
        }
    }

    private void ProcessOutputs(T param, BuildContext context, Dictionary<string, string> parties)
    {
        int outputIndex = 0;
        foreach (OutputConfig<T> config in _outputConfigs)
        {
            OutputOptions outputOptions = new() { To = "", Amount = null, Datum = null };
            config(outputOptions, param);
            if (
                !string.IsNullOrEmpty(outputOptions.AssociatedInputId) &&
                !string.IsNullOrEmpty(outputOptions.Id) &&
                context.AssociationsByInputId.TryGetValue(outputOptions.AssociatedInputId, out Dictionary<string, int>? associations)
            )
            {
                associations[outputOptions.Id] = outputIndex;
            }

            TransactionOutput output = outputOptions.BuildOutput(parties, FeeEngine.Parameter(context.TxBuilder.ProtocolParams?.AdaPerUTxOByte, nameof(ProtocolParams.AdaPerUTxOByte)));

            _ = context.TxBuilder.AddOutput(output);

            outputIndex++;
        }
    }

    private void ProcessWithdrawals(T param, BuildContext context, Dictionary<string, string> parties)
    {
        Dictionary<RewardAccount, ulong> rewards = [with(CborMap<RewardAccount, ulong>.KeyComparer)];
        foreach (WithdrawalConfig<T> config in _withdrawalConfigs)
        {
            WithdrawalOptions<T> withdrawalOptions = new() { From = "", Amount = 0 };
            config(withdrawalOptions, param);
            if (withdrawalOptions.From.Length != 0)
            {
                WalletAddress withdrawalAddress = WalletAddress.FromBech32(parties[withdrawalOptions.From]);
                rewards.Add(new RewardAccount(withdrawalAddress.BytesNoCopy), withdrawalOptions.Amount);
            }
            // Inline witness script (no reference input) — embed it in the witness set.
            if (withdrawalOptions.Script is { } script)
            {
                _ = context.TxBuilder.AddPlutusScript(script);
            }
            if (withdrawalOptions.RedeemerBuilder is not null || withdrawalOptions.Redeemer is not null)
            {
                context.IsSmartContractTx = true;
            }
        }

        if (rewards.Count > 0)
        {
            _ = context.TxBuilder.SetWithdrawals(Withdrawals.Create(CborMap<RewardAccount, ulong>.Create(rewards)));
        }
    }

    private static void CopyRedeemers(RedeemerMap? source, Dictionary<RedeemerKey, RedeemerValue> target)
    {
        if (source is not { } map) { return; }
        foreach ((RedeemerKey key, RedeemerValue value) in map.Value) { target[key] = value; }
    }

    private static List<ResolvedInput> GetSpecifiedInputsUtxos(List<TransactionInput> specifiedInputs,
        SortedDictionary<TransactionInput, ResolvedInput> utxoLookup)
    {
        List<ResolvedInput> specifiedInputsUtxos = [with(specifiedInputs.Count)];

        foreach (TransactionInput input in specifiedInputs)
        {
            if (utxoLookup.TryGetValue(input, out ResolvedInput? utxo))
            {
                specifiedInputsUtxos.Add(utxo);
            }
        }

        return specifiedInputsUtxos;
    }

    private static Dictionary<string, int> GetInputIdToOrderedIndex(
        Dictionary<string, TransactionInput> inputsById,
        SortedDictionary<TransactionInput, int> inputLookup)
    {
        Dictionary<string, int> inputIdToOrderedIndex = [with(inputsById.Count)];

        foreach ((string inputId, TransactionInput input) in inputsById)
        {
            if (inputLookup.TryGetValue(input, out int index))
            {
                inputIdToOrderedIndex[inputId] = index;
            }
        }

        return inputIdToOrderedIndex;
    }

    private static Dictionary<string, (ulong inputIndex, Dictionary<string, int> outputIndices)> GetIndexedAssociations(Dictionary<string, Dictionary<string, int>> associationsByInputId, Dictionary<string, int> inputIdToOrderedIndex)
    {
        Dictionary<string, (ulong inputIndex, Dictionary<string, int> outputIndices)> indexedAssociations = [];
        foreach ((string inputId, Dictionary<string, int> roleToOutputIndex) in associationsByInputId)
        {
            // "fee" names outputs tied to no input: a hook reads them as a redeemer builder does.
            if (inputIdToOrderedIndex.TryGetValue(inputId, out int inputIndex) || inputId == "fee")
            {
                indexedAssociations[inputId] = ((ulong)inputIndex, new Dictionary<string, int>(roleToOutputIndex));
            }
        }
        return indexedAssociations;
    }

    // A hook may move, change, add or remove outputs, so each output before it is paired with at most one output after it, and each after with at most one
    // before. First, an output the hook handed on (the same value, so the same buffer) is found by its buffer. Then, of the outputs left on both sides, the n-th
    // of equal bytes is the n-th. A named output still not found keeps its index when the hook left as many outputs and none of the found ones stands there;
    // else the hook removed it.
    private static void FindNamedOutputs(BuildContext context, List<TransactionOutput> before)
    {
        IReadOnlyList<TransactionOutput> after = context.TxBuilder.Outputs;
        int[] found = [.. Enumerable.Repeat(-1, before.Count)];
        Pair(static (left, right) => left.Raw.Equals(right.Raw));
        Pair(Same);
        foreach (Dictionary<string, int> outputIndices in context.AssociationsByInputId.Values)
        {
            foreach ((string outputId, int index) in outputIndices.ToList())
            {
                outputIndices[outputId] = found[index] >= 0 ? found[index] : after.Count == before.Count && !found.Contains(index) ? index
                    : throw new InvalidOperationException($"A pre-build hook removed the output \"{outputId}\": a hook may move an output that has an Id, or change it where it stands if it leaves as many outputs.");
            }
        }

        void Pair(Func<TransactionOutput, TransactionOutput, bool> equal)
        {
            for (int index = 0; index < before.Count; index++)
            {
                if (found[index] < 0)
                {
                    found[index] = Enumerable.Range(0, after.Count).FirstOrDefault(at => equal(after[at], before[index]) && !found.Contains(at), -1);
                }
            }
        }

        static bool Same(TransactionOutput left, TransactionOutput right) =>
            CborSerializer.SerializeToMemory(left).Span.SequenceEqual(CborSerializer.SerializeToMemory(right).Span);
    }

    private static Dictionary<string, string> MergeParties(Dictionary<string, string> staticParties, string? changeParty, Dictionary<string, (string address, bool isChange)> dynamicParties)
    {
        Dictionary<string, string> result = [with(staticParties)];
        foreach ((string key, (string address, bool isChange) value) in dynamicParties)
        {
            result[key] = value.address;
        }

        string[] claims = [.. dynamicParties.Keys.Where(key => key == "change" || dynamicParties[key].isChange).Order(StringComparer.Ordinal)];
        string[] addresses = [.. claims.Select(key => dynamicParties[key].address).Distinct(StringComparer.OrdinalIgnoreCase)];
        if (addresses.Length > 1)
        {
            throw new InvalidOperationException($"The parameters give the change to more than one address, through the parties {string.Join(", ", claims.Select(key => $"\"{key}\""))}. Flag one party as the change; a party named \"change\" counts as flagged.");
        }
        if (addresses.Length == 1)
        {
            result["change"] = addresses[0];
        }
        else if (changeParty is not null && dynamicParties.TryGetValue(changeParty, out (string address, bool isChange) replacement))
        {
            result["change"] = replacement.address;
        }
        return result;
    }

    private sealed class BuildRun
    {
        public ProtocolParams? ProtocolParams { get; set; }
        public (List<ResolvedInput>, List<ResolvedInput>)? Utxos { get; set; }
        public List<ResolvedInput>? Selected { get; set; }
        public HashSet<ResolvedInput> Reserved { get; } = [];
        public (int, int) Progress => (Reserved.Count, Selected?.Count ?? -1);
        public TxBuilder? Finalizer { get; set; }
    }

    private sealed class BuildContext
    {
        public TransactionBuilder TxBuilder { get; set; } = null!;
        public bool IsSmartContractTx { get; set; }
        public List<TransactionInput> ReferenceInputs { get; set; } = [];
        public Dictionary<string, TransactionInput> InputsById { get; } = [];
        public Dictionary<string, TransactionInput> ReferenceInputsById { get; } = [];
        public Dictionary<string, Dictionary<string, int>> AssociationsByInputId { get; } = [];
        public List<string> InputAddresses { get; } = [];
        public List<string> Payers { get; } = [];
        public List<TransactionInput> SpecifiedInputs { get; set; } = [];
        public List<ResolvedInput> PreResolvedUtxos { get; } = [];
        public List<TransactionInput> UnresolvedOutRefs { get; } = [];
        public Dictionary<RedeemerKey, RedeemerValue> Redeemers { get; } = [with(Builders.TxBuilder.RedeemerKeyComparer)];
        public HashSet<PoolId> UpdatedPools { get; } = [];
    }
}
