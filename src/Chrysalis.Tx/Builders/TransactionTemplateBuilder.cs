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
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Utils;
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
    public static TransactionTemplateBuilder<T> Create<T>(ICardanoDataProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return TransactionTemplateBuilder<T>.CreateInternal(provider);
    }
}

/// <summary>
/// Template-based transaction builder that simplifies common transaction patterns.
/// </summary>
/// <typeparam name="T">The transaction parameter type.</typeparam>
public sealed class TransactionTemplateBuilder<T>
{
    private ICardanoDataProvider? _provider;
    private string? _changeAddress;
    private readonly Dictionary<string, string> _staticParties = [];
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
    private ulong _validTo;
    private Func<Transaction, IReadOnlyList<ResolvedInput>, CancellationToken, Task<IReadOnlyList<Plutus.VM.Models.EvaluationResult>>>? _evaluator;
    private CoinSelectionStrategy _coinSelectionStrategy = CoinSelectionStrategy.LargestFirst;
    private ulong _feePadding;
    private ulong? _minimumFee;

    /// <summary>
    /// Internal factory method called by the non-generic companion class.
    /// </summary>
    /// <param name="provider">The Cardano data provider.</param>
    /// <returns>A new template builder instance.</returns>
    internal static TransactionTemplateBuilder<T> CreateInternal(ICardanoDataProvider provider) => new TransactionTemplateBuilder<T>().SetProvider(provider);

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
    /// <returns>This builder for chaining.</returns>
    public TransactionTemplateBuilder<T> UseCoinSelector(CoinSelectionStrategy strategy)
    {
        _coinSelectionStrategy = strategy;
        return this;
    }

    /// <summary>
    /// Adds a padding to every fee the template calculates.
    /// </summary>
    /// <param name="padding">The padding in lovelace.</param>
    /// <returns>This builder for chaining.</returns>
    public TransactionTemplateBuilder<T> SetFeePadding(ulong padding)
    {
        _feePadding = padding;
        return this;
    }

    /// <summary>
    /// Sets a floor under the fee.
    /// </summary>
    /// <param name="minFee">The least fee in lovelace.</param>
    /// <returns>This builder for chaining.</returns>
    public TransactionTemplateBuilder<T> SetMinimumFee(ulong minFee)
    {
        _minimumFee = minFee;
        return this;
    }

    /// <summary>
    /// Adds a pre-build hook for custom transaction modifications.
    /// The template's generated redeemers are built after every hook, against the inputs, reference inputs, mint and withdrawals the hooks leave.
    /// </summary>
    /// <param name="preBuildHook">The hook to execute before building.</param>
    /// <returns>This builder for chaining.</returns>
    public TransactionTemplateBuilder<T> AddPreBuildHook(PreBuildHook<T> preBuildHook)
    {
        ArgumentNullException.ThrowIfNull(preBuildHook);
        _preBuildHooks.Add(preBuildHook);
        return this;
    }

    private TransactionTemplateBuilder<T> SetProvider(ICardanoDataProvider provider)
    {
        _provider = provider;
        return this;
    }

    /// <summary>
    /// Adds an input configuration to the template.
    /// </summary>
    /// <param name="config">The input configuration delegate.</param>
    /// <returns>This builder for chaining.</returns>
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
    /// <returns>This builder for chaining.</returns>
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
    /// <returns>This builder for chaining.</returns>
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
    /// <returns>This builder for chaining.</returns>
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
    /// <returns>This builder for chaining.</returns>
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
    /// <returns>This builder for chaining.</returns>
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
    /// <returns>This builder for chaining.</returns>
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
    /// <returns>This builder for chaining.</returns>
    public TransactionTemplateBuilder<T> SetNativeScript(NativeScriptBuilder<T> nativeScriptBuilder)
    {
        ArgumentNullException.ThrowIfNull(nativeScriptBuilder);
        _nativeScriptBuilder = nativeScriptBuilder;
        return this;
    }

    /// <summary>
    /// Adds a required signer party identifier.
    /// </summary>
    /// <param name="signer">The party identifier for the required signer.</param>
    /// <returns>This builder for chaining.</returns>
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
    /// <returns>This builder for chaining.</returns>
    public TransactionTemplateBuilder<T> SetValidFrom(ulong slot)
    {
        _validFrom = slot;
        return this;
    }

    /// <summary>
    /// Sets the validity end slot (TTL).
    /// </summary>
    /// <param name="slot">The end slot number.</param>
    /// <returns>This builder for chaining.</returns>
    public TransactionTemplateBuilder<T> SetValidTo(ulong slot)
    {
        _validTo = slot;
        return this;
    }

    /// <summary>
    /// Adds a static party mapping with optional change designation.
    /// </summary>
    /// <param name="partyIdent">The party identifier.</param>
    /// <param name="party">The Bech32 address.</param>
    /// <param name="isChange">Whether this party receives change.</param>
    /// <returns>This builder for chaining.</returns>
    public TransactionTemplateBuilder<T> AddStaticParty(string partyIdent, string party, bool isChange = false)
    {
        ArgumentNullException.ThrowIfNull(partyIdent);
        ArgumentNullException.ThrowIfNull(party);

        if (isChange)
        {
            _changeAddress = partyIdent;
        }
        _staticParties[partyIdent] = party;
        return this;
    }

    /// <summary>
    /// Sets the change address directly. Shorthand for AddStaticParty("change", address, true).
    /// </summary>
    public TransactionTemplateBuilder<T> SetChangeAddress(string bech32Address)
    {
        ArgumentNullException.ThrowIfNull(bech32Address);
        return AddStaticParty("change", bech32Address, true);
    }

    /// <summary>
    /// Excludes a specific UTxO from coin selection. Use this to reserve UTxOs
    /// that should not be consumed by automatic coin selection (e.g., boot UTxOs
    /// needed by future transactions).
    /// </summary>
    /// <param name="utxoRef">The transaction outref to exclude.</param>
    /// <returns>This builder for chaining.</returns>
    public TransactionTemplateBuilder<T> ExcludeUtxo(TransactionInput utxoRef)
    {
        _excludedUtxos.Add(utxoRef);
        return this;
    }

    private async Task<PostMaryTransaction> EvaluateTemplate(T param, bool eval, CancellationToken cancellationToken)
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

    private async Task<PostMaryTransaction?> Attempt(T param, bool eval, BuildRun run, CancellationToken cancellationToken)
    {
        BuildContext context = new()
        {
            TxBuilder = TransactionBuilder.Create(run.ProtocolParams ??= await _provider!.GetParametersAsync(cancellationToken).ConfigureAwait(false))
        };

        Dictionary<string, string> parties = ResolveParties(param);

        if (_validFrom is { } validFrom)
        {
            _ = context.TxBuilder.SetValidFrom(validFrom);
        }

        if (_validTo > 0)
        {
            _ = context.TxBuilder.SetValidTo(_validTo);
        }

        if (!parties.TryGetValue("change", out string? changeAddrBech32))
        {
            throw new InvalidOperationException("Change address not configured. Call SetChangeAddress() or AddStaticParty(\"change\", address, true).");
        }
        WalletAddress changeAddress = WalletAddress.FromBech32(changeAddrBech32);

        context.AssociationsByInputId["fee"] = [];

        ProcessInputs(param, context);
        ProcessMints(param, context);

        // Mark as smart contract tx if any certificate has a redeemer
        if (_certificateConfigs.Count > 0)
        {
            context.IsSmartContractTx = true;
        }

        const ulong feeBuffer = 5_000_000;
        int changeIndex = 0;
        ProcessOutputs(param, context, parties, ref changeIndex, 0);
        ProcessWithdrawals(param, context, parties);

        (List<ResolvedInput> utxos, List<ResolvedInput> allUtxos) = run.Utxos ??= await GetAllUtxos(parties, context, cancellationToken).ConfigureAwait(false);

        Dictionary<(TxId, ulong), ResolvedInput> utxoLookup = [];
        foreach (ResolvedInput utxo in allUtxos)
        {
            utxoLookup[(utxo.Outref.TransactionId, utxo.Outref.Index)] = utxo;
        }
        List<ResolvedInput> specifiedInputsUtxos = GetSpecifiedInputsUtxos(context.SpecifiedInputs, utxoLookup);

        HashSet<(TxId, ulong)> excludedOutRefs = [.. context.SpecifiedInputs.Concat(_excludedUtxos).Concat(context.ReferenceInputs)
            .Select(input => (input.TransactionId, input.Index))];
        List<ResolvedInput> pool = [.. utxos.DistinctBy(utxo => (utxo.Outref.TransactionId, utxo.Outref.Index))
            .Where(utxo => !run.Reserved.Contains(utxo) && !excludedOutRefs.Contains((utxo.Outref.TransactionId, utxo.Outref.Index)))];

        // An estimate the wallet cannot meet is not a verdict. Balance sees the later terms.
        List<ResolvedInput> selected = run.Selected ??= TxBuilder.Choose(pool,
            TransactionBuilderExtensions.Shortfall(context.TxBuilder, specifiedInputsUtxos, feeBuffer) ?? Lovelace.Create(0),
            orLargest: specifiedInputsUtxos.Count == 0, strategy: _coinSelectionStrategy);

        // Create a prioritized list of inputs for collateral selection
        List<ResolvedInput> prioritizedInputsForCollateral = [.. selected];

        HashSet<(TxId, ulong)> selectedInputIds = [.. selected
            .Select(i => (i.Outref.TransactionId, i.Outref.Index))];
        if (context.IsSmartContractTx)
        {
            // Add remaining UTXOs that were not selected
            IOrderedEnumerable<ResolvedInput> remainingUtxos = utxos
                .Where(u => !selectedInputIds.Contains((u.Outref.TransactionId, u.Outref.Index)))
                .OrderByDescending(u => u.Output.Amount.Lovelace);

            prioritizedInputsForCollateral.AddRange(remainingUtxos);
        }

        // Add coin-selected inputs (change output built by Finalize)
        foreach (ResolvedInput consumedInput in selected)
        {
            utxoLookup[(consumedInput.Outref.TransactionId, consumedInput.Outref.Index)] = consumedInput;
            _ = context.TxBuilder.AddInput(consumedInput.Outref);
        }

        List<TransactionInput> sortedInputs = [.. context.TxBuilder.Inputs
            .OrderBy(e => e.TransactionId)
            .ThenBy(e => e.Index)];
        _ = context.TxBuilder.SetInputs(sortedInputs);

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
                _ = context.TxBuilder.AddRequiredSigner(new KeyHash(address.GetPaymentKeyHash()!));
            }
        }

        // Template certificates join the body before the hooks; the redeemers follow the hooks.
        AddCertificates(param, context);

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
            Dictionary<string, ulong> refInputIdToOrderedIndex = GetRefInputIdToOrderedIndex(context.ReferenceInputsById, [.. (context.TxBuilder.ReferenceInputs ?? []).Order(TxBuilder.InputComparer)]);
            InputOutputMapping mapping = new();

            foreach ((string inputId, int index) in inputIdToOrderedIndex)
            {
                mapping.AddInput(inputId, (ulong)index);
            }

            foreach ((string refInputId, ulong refInputIndex) in refInputIdToOrderedIndex)
            {
                mapping.AddReferenceInput(refInputId, refInputIndex);
            }

            foreach ((string inputId, (ulong inputIndex, Dictionary<string, int> outputIndices) outputsDict) in stringIndexedAssociations)
            {
                foreach ((string outputId, int outputIndex) in outputsDict.outputIndices)
                {
                    mapping.AddOutput(inputId, outputId, (ulong)outputIndex);
                }
            }

            hook(context.TxBuilder, mapping, param);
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
        // Hooks can also change the spending set. Price exactly the inputs the body will carry.
        List<ResolvedInput> spending = [with(context.TxBuilder.Inputs.Count)];
        HashSet<(TxId, ulong)> spendingOutrefs = [];
        foreach (TransactionInput input in context.TxBuilder.Inputs)
        {
            (TxId, ulong) key = (input.TransactionId, input.Index);
            if (!spendingOutrefs.Add(key))
            {
                throw new InvalidOperationException($"Duplicate spending input {input.TransactionId}#{input.Index}.");
            }
            spending.Add(utxoLookup.TryGetValue(key, out ResolvedInput? resolved)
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
        List<ResolvedInput> retryPool = [.. pool.Except(reserved).Where(utxo =>
        {
            (TxId, ulong) key = (utxo.Outref.TransactionId, utxo.Outref.Index);
            return !spendingOutrefs.Contains(key) || selectedInputIds.Contains(key);
        })];
        List<ResolvedInput> spare = [.. retryPool.Except(selected)];

        // Finalize prices this attempt, or removes the inputs it needs from spare.
        TxBuilder finalizer = run.Finalizer ??= new TxBuilder(_provider!).SetChangeAddress(changeAddrBech32);
        if (_evaluator is not null)
        {
            _ = finalizer.UseEvaluator(_evaluator);
        }
        _ = finalizer.UseCoinSelector(_coinSelectionStrategy).SetFeePadding(_feePadding);
        if (_minimumFee is { } minimumFee)
        {
            _ = finalizer.SetMinimumFee(minimumFee);
        }
        PostMaryTransaction? result = await finalizer.Finalize(context.TxBuilder, changeAddrBech32, spending, allUtxos,
            prioritizedInputsForCollateral, spare, eval, cancellationToken).ConfigureAwait(false);
        if (!result.HasValue)
        {
            run.Selected = [.. retryPool.Except(spare)];
        }
        return result;
    }

    /// <summary>
    /// Builds the transaction template into an executable delegate.
    /// </summary>
    /// <param name="eval">Whether to evaluate Plutus scripts.</param>
    /// <returns>A delegate that builds transactions from parameters.</returns>
    public TransactionTemplate<T> Build(bool eval = true) => async (param, cancellationToken) =>
        await EvaluateTemplate(param, eval, cancellationToken).ConfigureAwait(false);

    private Dictionary<string, string> ResolveParties(T param)
    {
        Dictionary<string, (string address, bool isChange)> additionalParties = param is ITransactionParameters parameters
            ? parameters.Parties ?? []
            : [];
        return MergeParties(_staticParties, additionalParties);
    }

    private static Dictionary<(TxId TransactionId, ulong Index), int> CreateInputLookup(List<TransactionInput> sortedInputs)
    {
        Dictionary<(TxId, ulong), int> inputLookup = [];

        for (int i = 0; i < sortedInputs.Count; i++)
        {
            TransactionInput input = sortedInputs[i];
            inputLookup[(input.TransactionId, input.Index)] = i;
        }

        return inputLookup;
    }

    private async Task<(List<ResolvedInput> changeUtxos, List<ResolvedInput> allUtxos)> GetAllUtxos(
    Dictionary<string, string> parties,
    BuildContext context,
    CancellationToken cancellationToken)
    {
        // Collect all unique addresses that need UTxO fetching
        HashSet<string> addressesToFetch = [parties["change"]!];

        foreach (string address in context.InputAddresses.Distinct())
        {
            if (address != _changeAddress && parties.TryGetValue(address, out string? resolvedAddress))
            {
                _ = addressesToFetch.Add(resolvedAddress);
            }
        }

        // Single batched call instead of multiple sequential calls
        List<ResolvedInput> allUtxos = addressesToFetch.Count > 0
            ? await _provider!.GetUtxosAsync([.. addressesToFetch], cancellationToken).ConfigureAwait(false)
            : [];

        // Add pre-resolved UTxOs (from InputOptions.Utxo / ReferenceInputOptions.Utxo)
        allUtxos.AddRange(context.PreResolvedUtxos);

        // Fetch unresolved outrefs (UtxoRef without From or Utxo)
        foreach (TransactionInput outRef in context.UnresolvedOutRefs)
        {
            ResolvedInput resolved = await _provider!.GetUtxoByOutRefAsync(outRef.TransactionId, outRef.Index, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"UTxO not found: {outRef.TransactionId}#{outRef.Index}. The UTxO may have been spent or the provider may not have indexed it yet.");
            allUtxos.Add(resolved);
        }

        // Separate change UTxOs for specific processing
        byte[] changeAddr = WalletAddress.FromBech32(parties["change"]).BytesNoCopy;
        List<ResolvedInput> changeUtxos = [.. allUtxos.Where(utxo => utxo.Output.Address.Span.SequenceEqual(changeAddr))];
        return (changeUtxos, allUtxos);
    }

    // Template certificates join the body before the hooks, so a hook's own certificates follow them. Each redeemer goes to
    // RedeemerSet, as a hook's does, and is kept to be copied into the map, if there is one, once the hooks have run.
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
                    _ = context.TxBuilder.RedeemerSet.AddCert(certIndex, redeemer);
                    context.CertificateRedeemers.Add((certIndex, redeemer));
                }
            }
        }
    }

    // Builds the redeemers from the body the hooks left: every index below is read from it, and the callbacks see its inputs.
    private void BuildRedeemers(BuildContext buildContext, T param, Dictionary<string, string> parties, List<ResolvedInput> spending)
    {
        buildContext.TxBuilder.IntegrateWithdrawals();
        List<TransactionInput> sortedInputs = [.. buildContext.TxBuilder.Inputs.Order(TxBuilder.InputComparer)];
        Dictionary<(TxId TransactionId, ulong Index), int> inputsNow = CreateInputLookup(sortedInputs);
        Dictionary<string, int> inputIdToIndex = GetInputIdToOrderedIndex(buildContext.InputsById, inputsNow);

        InputOutputMapping mapping = new();
        mapping.SetResolvedInputs(spending);
        foreach ((string inputId, int inputIndex) in inputIdToIndex)
        {
            mapping.AddInput(inputId, (ulong)inputIndex);
        }

        foreach ((string refInputId, ulong refInputIndex) in GetRefInputIdToOrderedIndex(buildContext.ReferenceInputsById, [.. (buildContext.TxBuilder.ReferenceInputs ?? []).Order(TxBuilder.InputComparer)]))
        {
            mapping.AddReferenceInput(refInputId, refInputIndex);
        }

        // An Id whose input a hook removed passes on no outputs; "fee" names outputs tied to no input.
        foreach ((string inputId, Dictionary<string, int> outputsDict) in buildContext.AssociationsByInputId.Where(association => association.Key == "fee" || inputIdToIndex.ContainsKey(association.Key)))
        {
            foreach ((string outputId, int outputIndex) in outputsDict)
            {
                mapping.AddOutput(inputId, outputId, (ulong)outputIndex);
            }
        }

        foreach (InputConfig<T> config in _inputConfigs)
        {
            InputOptions<T> inputOptions = new();
            config(inputOptions, param);

            // An input the template placed, by Id or by UTxO reference, and a hook removed has no spend purpose: name it, whether its redeemer is a builder or a map. An Id the template never placed keeps the missing-key error.
            if ((inputOptions.Redeemer is not null || inputOptions.RedeemerBuilder is not null)
                && (inputOptions.UtxoRef ?? inputOptions.Utxo?.Outref) is { } placed && !inputsNow.ContainsKey((placed.TransactionId, placed.Index)))
            {
                string input = string.IsNullOrEmpty(inputOptions.Id) ? $"{placed.TransactionId}#{placed.Index}" : $"\"{inputOptions.Id}\"";
                throw new InvalidOperationException($"A pre-build hook removed the spending input {input}, which has a spend redeemer {(inputOptions.RedeemerBuilder is null ? "map" : "builder")}.");
            }

            CopyRedeemers(inputOptions.Redeemer, buildContext.Redeemers);

            if (inputOptions.RedeemerBuilder != null)
            {
                if (inputOptions.Id is not null)
                {
                    ulong inputIndex = (ulong)inputIdToIndex[inputOptions.Id];
                    Redeemer<ICborType> redeemerObj = inputOptions.RedeemerBuilder(mapping, param, buildContext.TxBuilder);

                    if (redeemerObj != null)
                    {
                        ProcessRedeemer(buildContext, redeemerObj, inputIndex);
                    }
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

            // A policy the template minted and a hook removed has no mint purpose: a redeemer map for it is stale. Name the policy.
            if (mintOptions.Redeemer is not null && mintOptions.Assets.Count > 0 && mintOptions.Policy is { } removed && !mintIndices.ContainsKey(removed.ToString()))
            {
                throw new InvalidOperationException($"A pre-build hook removed the minted policy \"{Convert.ToHexString(removed.AsSpan())}\", which has a mint redeemer map.");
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

        // A certificate redeemer joins the map when there is one, generated or set by a hook (even an empty one); else it stays in
        // RedeemerSet, which a pre-build hook may have added to. A map a hook set is copied last: its entry wins on a shared key.
        RedeemerMap? hooked = buildContext.TxBuilder.Redeemers is RedeemerMap map ? map : null;
        if (buildContext.Redeemers.Count > 0 || hooked is not null)
        {
            foreach ((int certIndex, PlutusData redeemer) in buildContext.CertificateRedeemers)
            {
                buildContext.Redeemers[RedeemerKey.Create((int)RedeemerTag.Cert, (ulong)certIndex)] =
                    RedeemerValue.Create(redeemer, RedeemerBuilder.DefaultExUnits());
            }
        }

        CopyRedeemers(hooked, buildContext.Redeemers);
    }

    private static void ProcessRedeemer(BuildContext buildContext, object redeemerObj, ulong index)
    {
        ArgumentNullException.ThrowIfNull(redeemerObj);

        try
        {
            dynamic redeemer = redeemerObj;
            RedeemerTag redeemerTag;
            PlutusData redeemerData;
            ExUnits redeemerExUnits;

            try
            {
                redeemerTag = redeemer.Tag;

                redeemerData = TxBuilder.ToPlutusData((ICborType)redeemer.Data);

                redeemerExUnits = redeemer.ExUnits;

                RedeemerKey key = RedeemerKey.Create((int)redeemerTag, index);

                RedeemerValue value = RedeemerValue.Create(redeemerData, redeemerExUnits);

                buildContext.Redeemers[key] = value;
            }
            catch (Exception error) when (error is InvalidOperationException or (CborDecodeException and not CborValidationException))
            {
                // Property extraction failed - skip this redeemer
            }
        }
        catch (InvalidOperationException)
        {
            // Dynamic binding failed - skip this redeemer
        }
    }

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
                _ = context.TxBuilder.AddInput(inputOptions.UtxoRef.Value);
            }

            if (inputOptions.Redeemer is not null || inputOptions.RedeemerBuilder is not null)
            {
                context.IsSmartContractTx = true;
            }

            if (inputOptions.From is not null)
            {
                context.InputAddresses.Add(inputOptions.From);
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
                    TokenBundleMint.Create(CborMap<ReadOnlyMemory<byte>, long>.Create([new(HexStringCache.FromHexString(assetName), amount)])))])));
            }
        }
    }

    private void ProcessOutputs(T param, BuildContext context, Dictionary<string, string> parties, ref int changeIndex, ulong fee)
    {
        int outputIndex = 0;
        foreach (OutputConfig<T> config in _outputConfigs)
        {
            OutputOptions outputOptions = new() { To = "", Amount = null, Datum = null };
            config(outputOptions, param, fee);
            if (
                !string.IsNullOrEmpty(outputOptions.AssociatedInputId) &&
                !string.IsNullOrEmpty(outputOptions.Id) &&
                context.AssociationsByInputId.TryGetValue(outputOptions.AssociatedInputId, out Dictionary<string, int>? associations)
            )
            {
                associations[outputOptions.Id] = outputIndex;
            }

            TransactionOutput output = outputOptions.BuildOutput(parties, context.TxBuilder.ProtocolParams?.AdaPerUTxOByte ?? 4310);

            _ = context.TxBuilder.AddOutput(output);

            changeIndex++;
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
        Dictionary<(TxId, ulong), ResolvedInput> utxoLookup)
    {
        List<ResolvedInput> specifiedInputsUtxos = [with(specifiedInputs.Count)];

        foreach (TransactionInput input in specifiedInputs)
        {
            (TxId TransactionId, ulong Index) key = (input.TransactionId, input.Index);
            if (utxoLookup.TryGetValue(key, out ResolvedInput? utxo))
            {
                specifiedInputsUtxos.Add(utxo);
            }
        }

        return specifiedInputsUtxos;
    }

    private static Dictionary<string, int> GetInputIdToOrderedIndex(
        Dictionary<string, TransactionInput> inputsById,
        Dictionary<(TxId TransactionId, ulong Index), int> inputLookup)
    {
        Dictionary<string, int> inputIdToOrderedIndex = [with(inputsById.Count)];

        foreach ((string inputId, TransactionInput input) in inputsById)
        {
            (TxId TransactionId, ulong Index) key = (input.TransactionId, input.Index);
            if (inputLookup.TryGetValue(key, out int index))
            {
                inputIdToOrderedIndex[inputId] = index;
            }
        }

        return inputIdToOrderedIndex;
    }

    private static Dictionary<string, ulong> GetRefInputIdToOrderedIndex(
    Dictionary<string, TransactionInput> refInputsById,
    List<TransactionInput> sortedRefInputs)
    {
        Dictionary<string, ulong> refInputIdToOrderedIndex = [];

        // Create lookup dictionary to avoid nested loops
        Dictionary<(TxId, ulong), int> refInputLookup = [];

        for (int i = 0; i < sortedRefInputs.Count; i++)
        {
            TransactionInput refInput = sortedRefInputs[i];
            refInputLookup[(refInput.TransactionId, refInput.Index)] = i;
        }

        foreach ((string refInputId, TransactionInput refInput) in refInputsById)
        {
            (TxId TransactionId, ulong Index) key = (refInput.TransactionId, refInput.Index);
            if (refInputLookup.TryGetValue(key, out int index))
            {
                refInputIdToOrderedIndex[refInputId] = (ulong)index;
            }
        }

        return refInputIdToOrderedIndex;
    }

    private static Dictionary<string, (ulong inputIndex, Dictionary<string, int> outputIndices)> GetIndexedAssociations(Dictionary<string, Dictionary<string, int>> associationsByInputId, Dictionary<string, int> inputIdToOrderedIndex)
    {
        Dictionary<string, (ulong inputIndex, Dictionary<string, int> outputIndices)> indexedAssociations = [];
        foreach ((string inputId, Dictionary<string, int> roleToOutputIndex) in associationsByInputId)
        {
            if (inputIdToOrderedIndex.TryGetValue(inputId, out int inputIndex))
            {
                indexedAssociations[inputId] = ((ulong)inputIndex, new Dictionary<string, int>(roleToOutputIndex));
            }
        }
        return indexedAssociations;
    }

    private Dictionary<string, string> MergeParties(Dictionary<string, string> staticParties, Dictionary<string, (string address, bool isChange)> dynamicParties)
    {
        Dictionary<string, string> result = [with(staticParties)];
        foreach ((string key, (string address, bool isChange) value) in dynamicParties)
        {
            if (value.isChange)
            {
                _changeAddress = value.address;
            }
            result[key] = value.address;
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
        public List<TransactionInput> SpecifiedInputs { get; set; } = [];
        public List<ResolvedInput> PreResolvedUtxos { get; } = [];
        public List<TransactionInput> UnresolvedOutRefs { get; } = [];
        public Dictionary<RedeemerKey, RedeemerValue> Redeemers { get; } = [with(Builders.TxBuilder.RedeemerKeyComparer)];
        public List<(int Index, PlutusData Data)> CertificateRedeemers { get; } = [];
    }
}
