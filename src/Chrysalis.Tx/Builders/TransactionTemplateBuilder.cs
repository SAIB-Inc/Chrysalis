using Chrysalis.Codec.Types;
using Chrysalis.Codec.Extensions.Cardano.Core.Common;
using Chrysalis.Codec.Extensions.Cardano.Core.Transaction;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Utils;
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
    private ulong _validFrom;
    private ulong _validTo;
    private Func<PostMaryTransaction, IReadOnlyList<ResolvedInput>, Task<IReadOnlyList<Plutus.VM.Models.EvaluationResult>>>? _evaluator;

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
        Func<PostMaryTransaction, IReadOnlyList<ResolvedInput>, Task<IReadOnlyList<Plutus.VM.Models.EvaluationResult>>> evaluator)
    {
        _evaluator = evaluator;
        return this;
    }

    /// <summary>
    /// Adds a pre-build hook for custom transaction modifications.
    /// </summary>
    /// <param name="preBuildHook">The hook to execute before building.</param>
    /// <returns>This builder for chaining.</returns>
    public TransactionTemplateBuilder<T> SetPreBuildHook(PreBuildHook<T> preBuildHook)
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
    /// Adds metadata configuration to the template.
    /// </summary>
    /// <param name="config">The metadata configuration delegate.</param>
    /// <returns>This builder for chaining.</returns>
    public TransactionTemplateBuilder<T> AddMetadata(MetadataConfig<T> config)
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
    /// Adds a native script builder to the template.
    /// </summary>
    /// <param name="nativeScriptBuilder">The native script builder delegate.</param>
    /// <returns>This builder for chaining.</returns>
    public TransactionTemplateBuilder<T> AddNativeScript(NativeScriptBuilder<T> nativeScriptBuilder)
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

    private async Task<PostMaryTransaction> EvaluateTemplate(T param, bool eval)
    {
        BuildRun run = new();
        while (true)
        {
            (int, int) before = run.Progress;
            if (await Attempt(param, eval, run).ConfigureAwait(false) is { } tx)
            {
                return tx;
            }
            if (run.Progress.CompareTo(before) <= 0)
            {
                throw new InvalidOperationException("Fee structure did not settle.");
            }
        }
    }

    private async Task<PostMaryTransaction?> Attempt(T param, bool eval, BuildRun run)
    {
        BuildContext context = new()
        {
            TxBuilder = TransactionBuilder.Create(run.Pparams ??= await _provider!.GetParametersAsync().ConfigureAwait(false))
        };

        Dictionary<string, string> parties = ResolveParties(param);

        if (_validFrom > 0)
        {
            _ = context.TxBuilder.SetValidityIntervalStart(_validFrom);
        }

        if (_validTo > 0)
        {
            _ = context.TxBuilder.SetTtl(_validTo);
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

        (List<ResolvedInput> utxos, List<ResolvedInput> allUtxos) = run.Utxos ??= await GetAllUtxos(parties, context).ConfigureAwait(false);

        TransactionInputEqualityComparer outrefs = new();
        Dictionary<(ReadOnlyMemory<byte>, ulong), ResolvedInput> utxoLookup = [with(outrefs)];
        foreach (ResolvedInput utxo in allUtxos)
        {
            utxoLookup[(utxo.Outref.TransactionId, utxo.Outref.Index)] = utxo;
        }
        List<ResolvedInput> specifiedInputsUtxos = GetSpecifiedInputsUtxos(context.SpecifiedInputs, utxoLookup);
        context.ResolvedInputs.AddRange(specifiedInputsUtxos);

        HashSet<(ReadOnlyMemory<byte>, ulong)> excludedOutRefs = context.SpecifiedInputs.Concat(_excludedUtxos).Concat(context.ReferenceInputs)
            .Select(input => (input.TransactionId, input.Index)).ToHashSet(outrefs);
        List<ResolvedInput> pool = [.. utxos.DistinctBy(utxo => (utxo.Outref.TransactionId, utxo.Outref.Index), outrefs)
            .Where(utxo => !run.Reserved.Contains(utxo) && !excludedOutRefs.Contains((utxo.Outref.TransactionId, utxo.Outref.Index)))];

        // An estimate the wallet cannot meet is not a verdict. Balance sees the later terms.
        List<ResolvedInput> selected = run.Selected ??= TxBuilder.Choose(pool,
            TransactionBuilderExtensions.Shortfall(context.TxBuilder, specifiedInputsUtxos, feeBuffer) ?? Lovelace.Create(0),
            orLargest: specifiedInputsUtxos.Count == 0);

        // Create a prioritized list of inputs for collateral selection
        List<ResolvedInput> prioritizedInputsForCollateral = [.. selected];

        HashSet<(ReadOnlyMemory<byte>, ulong)> selectedInputIds = selected
            .Select(i => (i.Outref.TransactionId, i.Outref.Index)).ToHashSet(outrefs);
        if (context.IsSmartContractTx)
        {
            // Add remaining UTXOs that were not selected
            IOrderedEnumerable<ResolvedInput> remainingUtxos = utxos
                .Where(u => !selectedInputIds.Contains((u.Outref.TransactionId, u.Outref.Index)))
                .OrderByDescending(u => u.Output.Amount().Lovelace());

            prioritizedInputsForCollateral.AddRange(remainingUtxos);
        }

        // Add coin-selected inputs (change output built by Finalize)
        foreach (ResolvedInput consumedInput in selected)
        {
            context.ResolvedInputs.Add(consumedInput);
            utxoLookup[(consumedInput.Outref.TransactionId, consumedInput.Outref.Index)] = consumedInput;
            _ = context.TxBuilder.AddInput(consumedInput.Outref);
        }

        List<TransactionInput> sortedInputs = [.. context.TxBuilder.Inputs
            .OrderBy(e => HexStringCache.ToHexString(e.TransactionId))
            .ThenBy(e => e.Index)];
        _ = context.TxBuilder.SetInputs(sortedInputs);

        List<TransactionInput> sortedRefInputs = [];
        if (context.TxBuilder.ReferenceInputs != null)
        {
            sortedRefInputs = [.. context.TxBuilder.ReferenceInputs
                .OrderBy(e => HexStringCache.ToHexString(e.TransactionId))
                .ThenBy(e => e.Index)];

            _ = context.TxBuilder.SetReferenceInputs(sortedRefInputs);
        }

        Dictionary<string, int> inputIdToOrderedIndex = GetInputIdToOrderedIndex(context.InputsById, sortedInputs);
        Dictionary<string, (ulong inputIndex, Dictionary<string, int> outputIndices)> stringIndexedAssociations = GetIndexedAssociations(context.AssociationsByInputId, inputIdToOrderedIndex);
        Dictionary<string, ulong> refInputIdToOrderedIndex = GetRefInputIdToOrderedIndex(context.ReferenceInputsById, sortedRefInputs);

        if (_requiredSigners.Count > 0)
        {
            foreach (string signer in _requiredSigners)
            {
                WalletAddress address = WalletAddress.FromBech32(parties[signer]);
                _ = context.TxBuilder.AddRequiredSigner(address.GetPaymentKeyHash()!);
            }
        }

        if (context.IsSmartContractTx)
        {
            Dictionary<string, ulong> inputIdToIndex = [];
            Dictionary<string, Dictionary<string, ulong>> outputMappings = [];

            // Create lookup dictionary instead of nested loops
            Dictionary<(ReadOnlyMemory<byte> TransactionId, ulong Index), int> sortedInputsLookup = CreateInputLookup(sortedInputs);

            foreach ((string inputId, TransactionInput input) in context.InputsById)
            {
                (ReadOnlyMemory<byte> TransactionId, ulong Index) inputKey = (input.TransactionId, input.Index);
                if (sortedInputsLookup.TryGetValue(inputKey, out int index))
                {
                    inputIdToIndex[inputId] = (ulong)index;
                }
            }

            foreach ((string inputId, Dictionary<string, int> associations) in context.AssociationsByInputId)
            {
                if (!outputMappings.TryGetValue(inputId, out Dictionary<string, ulong>? value))
                {
                    value = [];
                    outputMappings[inputId] = value;
                }

                foreach ((string outputId, int outputIndex) in associations)
                {
                    value[outputId] = (ulong)outputIndex;
                }
            }

            BuildRedeemers(context, param, parties, inputIdToIndex, refInputIdToOrderedIndex, outputMappings);

            if (context.Redeemers.Count > 0)
            {
                RedeemerMap redeemerMap = RedeemerMap.Create(CborMap<RedeemerKey, RedeemerValue>.Create(context.Redeemers));

                _ = context.TxBuilder.SetRedeemers(redeemerMap);
            }
        }

        if (_metadataConfig is not null)
        {
            Metadata metadata = _metadataConfig(param);
            _ = context.TxBuilder.SetMetadata(metadata);
            _ = context.TxBuilder.ComputeAndSetAuxDataHash();
        }

        if (_nativeScriptBuilder is not null)
        {
            NativeScript nativeScript = _nativeScriptBuilder(param);
            _ = context.TxBuilder.AddNativeScript(nativeScript);
        }

        foreach (PreBuildHook<T> hook in _preBuildHooks)
        {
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

        if (context.HasGeneratedSpendRedeemer && !sortedInputs.Select(input => (input.TransactionId, input.Index))
            .SequenceEqual(context.TxBuilder.Inputs.Order(TxBuilder.InputComparer).Select(input => (input.TransactionId, input.Index)), outrefs))
        {
            throw new InvalidOperationException("A pre-build hook changed the spending inputs after a spend redeemer was generated.");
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
        HashSet<(ReadOnlyMemory<byte>, ulong)> spendingOutrefs = [with(outrefs)];
        foreach (TransactionInput input in context.TxBuilder.Inputs)
        {
            (ReadOnlyMemory<byte>, ulong) key = (input.TransactionId, input.Index);
            if (!spendingOutrefs.Add(key))
            {
                throw new InvalidOperationException($"Duplicate spending input {Convert.ToHexStringLower(input.TransactionId.Span)}#{input.Index}.");
            }
            spending.Add(utxoLookup.TryGetValue(key, out ResolvedInput? resolved)
                ? resolved : TransactionBuilderExtensions.Resolve(input, allUtxos));
        }

        // Keep the template's picks in each retry, but let hooks add their own inputs again.
        List<ResolvedInput> retryPool = [.. pool.Except(reserved).Where(utxo =>
        {
            (ReadOnlyMemory<byte>, ulong) key = (utxo.Outref.TransactionId, utxo.Outref.Index);
            return !spendingOutrefs.Contains(key) || selectedInputIds.Contains(key);
        })];
        List<ResolvedInput> spare = [.. retryPool.Except(selected)];

        // Finalize prices this attempt, or removes the inputs it needs from spare.
        TxBuilder finalizer = run.Finalizer ??= new TxBuilder(_provider!).SetChangeAddress(changeAddrBech32);
        if (_evaluator is not null)
        {
            _ = finalizer.UseEvaluator(_evaluator);
        }
        PostMaryTransaction? result = await finalizer.Finalize(context.TxBuilder, changeAddrBech32, spending, allUtxos,
            prioritizedInputsForCollateral, spare, eval).ConfigureAwait(false);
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
    public TransactionTemplate<T> Build(bool eval = true) => async param =>
        await EvaluateTemplate(param, eval).ConfigureAwait(false);

    private Dictionary<string, string> ResolveParties(T param)
    {
        Dictionary<string, (string address, bool isChange)> additionalParties = param is ITransactionParameters parameters
            ? parameters.Parties ?? []
            : [];
        return MergeParties(_staticParties, additionalParties);
    }

    private static Dictionary<(ReadOnlyMemory<byte> TransactionId, ulong Index), int> CreateInputLookup(List<TransactionInput> sortedInputs)
    {
        Dictionary<(ReadOnlyMemory<byte>, ulong), int> inputLookup = [with(new TransactionInputEqualityComparer())];

        for (int i = 0; i < sortedInputs.Count; i++)
        {
            TransactionInput input = sortedInputs[i];
            inputLookup[(input.TransactionId, input.Index)] = i;
        }

        return inputLookup;
    }

    private sealed class TransactionInputEqualityComparer : IEqualityComparer<(ReadOnlyMemory<byte> TransactionId, ulong Index)>
    {
        public bool Equals((ReadOnlyMemory<byte> TransactionId, ulong Index) x, (ReadOnlyMemory<byte> TransactionId, ulong Index) y) => x.Index == y.Index && ReadOnlyMemoryComparer.Instance.Equals(x.TransactionId, y.TransactionId);

        public int GetHashCode((ReadOnlyMemory<byte> TransactionId, ulong Index) obj) => HashCode.Combine(ReadOnlyMemoryComparer.Instance.GetHashCode(obj.TransactionId), obj.Index);
    }

    private async Task<(List<ResolvedInput> changeUtxos, List<ResolvedInput> allUtxos)> GetAllUtxos(
    Dictionary<string, string> parties,
    BuildContext context)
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
            ? await _provider!.GetUtxosAsync([.. addressesToFetch]).ConfigureAwait(false)
            : [];

        // Add pre-resolved UTxOs (from InputOptions.Utxo / ReferenceInputOptions.Utxo)
        allUtxos.AddRange(context.PreResolvedUtxos);

        // Fetch unresolved outrefs (UtxoRef without From or Utxo)
        foreach (TransactionInput outRef in context.UnresolvedOutRefs)
        {
            string txHash = Convert.ToHexStringLower(outRef.TransactionId.Span);
            ResolvedInput resolved = await _provider!.GetUtxoByOutRefAsync(txHash, outRef.Index).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"UTxO not found: {txHash}#{outRef.Index}. The UTxO may have been spent or the provider may not have indexed it yet.");
            allUtxos.Add(resolved);
        }

        // Separate change UTxOs for specific processing
        byte[] changeAddr = WalletAddress.FromBech32(parties["change"]).ToBytes();
        List<ResolvedInput> changeUtxos = [.. allUtxos.Where(utxo => utxo.Output.Address().Span.SequenceEqual(changeAddr))];
        return (changeUtxos, allUtxos);
    }

    private void BuildRedeemers(
        BuildContext buildContext,
        T param,
        Dictionary<string, string> parties,
        Dictionary<string, ulong> inputIdToIndex,
        Dictionary<string, ulong> refInputIdToIndex,
        Dictionary<string, Dictionary<string, ulong>> outputMappings)
    {
        InputOutputMapping mapping = new();
        mapping.SetResolvedInputs(buildContext.ResolvedInputs);
        foreach ((string inputId, ulong inputIndex) in inputIdToIndex)
        {
            mapping.AddInput(inputId, inputIndex);
        }

        foreach ((string refInputId, ulong refInputIndex) in refInputIdToIndex)
        {
            mapping.AddReferenceInput(refInputId, refInputIndex);
        }

        foreach ((string inputId, Dictionary<string, ulong> outputsDict) in outputMappings)
        {
            foreach ((string outputId, ulong outputIndex) in outputsDict)
            {
                mapping.AddOutput(inputId, outputId, outputIndex);
            }
        }

        foreach (InputConfig<T> config in _inputConfigs)
        {
            InputOptions<T> inputOptions = new();
            config(inputOptions, param);

            CopyRedeemers(inputOptions.Redeemer, buildContext.Redeemers);

            if (inputOptions.RedeemerBuilder != null)
            {
                if (inputOptions.Id is not null)
                {
                    ulong inputIndex = inputIdToIndex[inputOptions.Id];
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
            RewardAccountComparer.Instance);
        foreach (WithdrawalConfig<T> config in _withdrawalConfigs)
        {
            WithdrawalOptions<T> withdrawalOptions = new() { From = "", Amount = 0 };
            config(withdrawalOptions, param);

            CopyRedeemers(withdrawalOptions.Redeemer, buildContext.Redeemers);

            if (withdrawalOptions.RedeemerBuilder != null
                && withdrawalOptions.From.Length != 0
                && parties.TryGetValue(withdrawalOptions.From, out string? account)
                && withdrawalIndices.TryGetValue(Convert.ToHexString(WalletAddress.FromBech32(account).ToBytes()), out int index))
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
            buildContext.TxBuilder.Mint is { } minted ? minted.Value.Select(kv => kv.Key) : [], ByteMemoryComparer.Instance);
        foreach (MintConfig<T> config in _mintConfigs)
        {
            MintOptions<T> mintOptions = new() { Policy = "", Assets = [] };
            config(mintOptions, param);

            CopyRedeemers(mintOptions.Redeemer, buildContext.Redeemers);

            if (mintOptions.RedeemerBuilder != null && mintIndices.TryGetValue(mintOptions.Policy, out int mintIndex))
            {
                Redeemer<ICborType> redeemer = mintOptions.RedeemerBuilder(mapping, param, buildContext.TxBuilder);

                if (redeemer != null)
                {
                    ProcessRedeemer(buildContext, redeemer, (ulong)mintIndex);
                }
            }
        }

        // A certificate redeemer points at the certificate's place in the body's list. It joins the
        // template's map when there is one; else it stays in RedeemerSet, where a pre-build hook may add more.
        bool certificatesInMap = buildContext.Redeemers.Count > 0;
        foreach (CertificateConfig<T> config in _certificateConfigs)
        {
            CertificateOptions<T> certOptions = new();
            config(certOptions, param);

            if (certOptions.Certificate is { } certificate)
            {
                _ = buildContext.TxBuilder.AddCertificate(certificate);
                int certIndex = buildContext.TxBuilder.CertificatesList!.Count - 1;

                if (certOptions.RedeemerData is { } redeemer)
                {
                    if (certificatesInMap)
                    {
                        buildContext.Redeemers[RedeemerKey.Create((int)RedeemerTag.Cert, (ulong)certIndex)] =
                            RedeemerValue.Create(redeemer, RedeemerBuilder.DefaultExUnits());
                    }
                    else
                    {
                        _ = buildContext.TxBuilder.RedeemerSet.AddCert(certIndex, redeemer);
                    }
                }
            }
        }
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
                buildContext.HasGeneratedSpendRedeemer |= redeemerTag == RedeemerTag.Spend;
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

            // Resolve UtxoRef from Utxo if provided directly
            if (inputOptions.Utxo is not null)
            {
                inputOptions.UtxoRef ??= inputOptions.Utxo.Outref;
                context.PreResolvedUtxos.Add(inputOptions.Utxo);
            }

            if (!string.IsNullOrEmpty(inputOptions.Id) && inputOptions.UtxoRef != null)
            {
                context.InputsById[inputOptions.Id] = inputOptions.UtxoRef.Value;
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
                if (!string.IsNullOrEmpty(referenceInputOptions.Id))
                {
                    context.ReferenceInputsById[referenceInputOptions.Id] = referenceInputOptions.UtxoRef.Value;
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
            MintOptions<T> mintOptions = new() { Policy = "", Assets = [] };
            config(mintOptions, param);

            if (mintOptions.RedeemerBuilder != null || mintOptions.Redeemer is not null)
            {
                context.IsSmartContractTx = true;
            }

            foreach ((string assetName, long amount) in mintOptions.Assets)
            {
                _ = context.TxBuilder.AddMint(MultiAssetMint.Create(CborMap<ReadOnlyMemory<byte>, TokenBundleMint>.Create([new(
                    HexStringCache.FromHexString(mintOptions.Policy),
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

            ITransactionOutput output = outputOptions.BuildOutput(parties, context.TxBuilder.Pparams?.AdaPerUTxOByte ?? 4310);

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
                rewards.Add(new RewardAccount(withdrawalAddress.ToBytes()), withdrawalOptions.Amount);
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
        Dictionary<(ReadOnlyMemory<byte>, ulong), ResolvedInput> utxoLookup)
    {
        List<ResolvedInput> specifiedInputsUtxos = [with(specifiedInputs.Count)];

        foreach (TransactionInput input in specifiedInputs)
        {
            (ReadOnlyMemory<byte> TransactionId, ulong Index) key = (input.TransactionId, input.Index);
            if (utxoLookup.TryGetValue(key, out ResolvedInput? utxo))
            {
                specifiedInputsUtxos.Add(utxo);
            }
        }

        return specifiedInputsUtxos;
    }

    private static Dictionary<string, int> GetInputIdToOrderedIndex(
        Dictionary<string, TransactionInput> inputsById,
        List<TransactionInput> sortedInputs)
    {
        Dictionary<string, int> inputIdToOrderedIndex = [with(inputsById.Count)];

        // Create lookup dictionary using memory comparer for transaction IDs
        Dictionary<(ReadOnlyMemory<byte> TransactionId, ulong Index), int> inputLookup = CreateInputLookup(sortedInputs);

        foreach ((string inputId, TransactionInput input) in inputsById)
        {
            (ReadOnlyMemory<byte> TransactionId, ulong Index) key = (input.TransactionId, input.Index);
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
        Dictionary<(ReadOnlyMemory<byte>, ulong), int> refInputLookup = [with(new TransactionInputEqualityComparer())];

        for (int i = 0; i < sortedRefInputs.Count; i++)
        {
            TransactionInput refInput = sortedRefInputs[i];
            refInputLookup[(refInput.TransactionId, refInput.Index)] = i;
        }

        foreach ((string refInputId, TransactionInput refInput) in refInputsById)
        {
            (ReadOnlyMemory<byte> TransactionId, ulong Index) key = (refInput.TransactionId, refInput.Index);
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
        public ProtocolParams? Pparams { get; set; }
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
        public bool HasGeneratedSpendRedeemer { get; set; }
        public List<TransactionInput> ReferenceInputs { get; set; } = [];
        public Dictionary<string, TransactionInput> InputsById { get; } = [];
        public Dictionary<string, TransactionInput> ReferenceInputsById { get; } = [];
        public Dictionary<string, Dictionary<string, int>> AssociationsByInputId { get; } = [];
        public List<string> InputAddresses { get; } = [];
        public List<ResolvedInput> ResolvedInputs { get; } = [];
        public List<TransactionInput> SpecifiedInputs { get; set; } = [];
        public List<ResolvedInput> PreResolvedUtxos { get; } = [];
        public List<TransactionInput> UnresolvedOutRefs { get; } = [];
        public Dictionary<RedeemerKey, RedeemerValue> Redeemers { get; } = [with(Builders.TxBuilder.RedeemerKeyComparer)];
    }
}
