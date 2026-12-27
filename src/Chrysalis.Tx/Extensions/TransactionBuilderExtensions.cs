using System.Buffers.Binary;
using Chrysalis.Codec;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Utils;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Fees;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Utils;

namespace Chrysalis.Tx.Extensions;

/// <summary>
/// Extension methods for fee calculation and script evaluation on the transaction builder.
/// </summary>
public static class TransactionBuilderExtensions
{
    /// <summary>
    /// Sets an exact fee. Without any resolved UTxOs, assumes no input carries a reference script and
    /// that <paramref name="mockWitnessFee"/> VKey witnesses sign. With UTxOs, that count is a floor.
    /// A nonzero <paramref name="defaultFee"/> is fixed and must cover its own minimum.
    /// Without a fixed fee, if what is left over is ADA alone and too little for a change output on top of the fee, the change output is removed and all of it is paid as fee.
    /// A change with more tokens than one output may hold (the protocol's maximum value size) is split over several outputs at the change address, each with at least its minimum coin.
    /// It adds no collateral return to collateral named with <see cref="TransactionBuilder.AddCollateral(TransactionInput)"/>, so a failing script takes all of it unless you set one with <see cref="TransactionBuilder.SetCollateralReturn(TransactionOutput)"/> (dropped when ADA-only collateral from <paramref name="availableInputs"/> is too small for a return and is taken whole); <see cref="TxBuilder.CompleteAsync(TransactionBuilder, CancellationToken)"/> adds the return.
    /// <paramref name="scripts"/> holds the Plutus scripts the transaction runs, those added to the builder and those in reference inputs: the script data hash covers their languages.
    /// With redeemers it must hold one, unless the builder already holds a script data hash.
    /// With neither redeemers nor witness datums, a script data hash the builder made is dropped.
    /// </summary>
    /// <exception cref="ArgumentException">The builder has redeemers and no script data hash, and <paramref name="scripts"/> holds no Plutus script.</exception>
    /// <exception cref="ArgumentException"><paramref name="changeAddress"/> is given without <paramref name="resolvedInputs"/>: the change is made from the resolved inputs, so the two go together.</exception>
    /// <exception cref="TransactionRuleException">The era of the builder is Dijkstra and a certificate states no deposit, or a script of the witness set is also the reference script of an output or of the collateral return, as <see cref="TransactionBuilder.Build"/> throws it.</exception>
    public static TransactionBuilder CalculateFee(
        this TransactionBuilder builder, List<Script> scripts, ulong defaultFee = 0, int mockWitnessFee = 1,
        List<ResolvedInput>? availableInputs = null, string? changeAddress = null,
        List<ResolvedInput>? resolvedInputs = null, List<ResolvedInput>? referenceInputs = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(scripts);
        ArgumentOutOfRangeException.ThrowIfNegative(mockWitnessFee);
        if (changeAddress is not null && resolvedInputs is null)
        {
            throw new ArgumentException("The change is made from the resolved inputs, so a change address needs them: pass resolvedInputs with changeAddress, or leave both out.", nameof(changeAddress));
        }
        builder.RejectSignatures();
        builder.IntegrateWithdrawals();
        builder.IntegrateRedeemerSet();
        if (RedeemerUnits(builder.Redeemers).Any() && !builder.HasScriptDataHash && !scripts.Exists(script => script.Version() > 0))
        {
            throw new ArgumentException("The transaction has redeemers, so it needs a script data hash over the languages of the Plutus scripts they run: "
                + "pass those scripts, the ones in reference inputs too, or set the hash with SetScriptDataHash.", nameof(scripts));
        }
        _ = builder.ComputeAndSetAuxDataHash();
        if (HasScriptData(builder, scripts))
        {
            _ = builder.ComputeAndSetScriptDataHash(scripts);
        }
        else if (builder.Redeemers is not { })
        {
            builder.DropMadeScriptDataHash();
        }

        List<ResolvedInput>? resolutions = resolvedInputs is null && availableInputs is null && referenceInputs is null ? null
            : [.. resolvedInputs ?? [], .. availableInputs ?? [], .. referenceInputs ?? []];
        // A call that throws leaves the outputs, the change mark and the fee taken from the change as they were before it.
        List<TransactionOutput> outputs = [.. builder.Outputs];
        int? changeIndex = builder.ChangeOutputIndex;
        ulong? changeFee = builder.ChangeFee;
        int changeParts = builder.ChangeParts;
        try
        {
            // The change as it was before the last CalculateFee took its fee, or the change that call dropped: pricing again takes the fee once.
            ulong? budget = builder.ChangeOutputIndex is { } i ? builder.Outputs[i].Amount.Lovelace + (builder.ChangeFee ?? 0) : builder.ChangeFee;
            if (changeAddress is not null)
            {
                List<ResolvedInput> spending = [.. builder.Inputs.Select(input => Resolve(input, resolutions!))];
                (ulong surplus, OutputValue? deficit) = BuildChangeOutput(builder, spending, changeAddress);
                if (deficit is { })
                {
                    throw InsufficientSpending(deficit, $"from {Counted(builder.Inputs.Count, "input")}");
                }
                budget = surplus;
            }
            ulong? fixedFee = defaultFee == 0 ? null : defaultFee;
            if (fixedFee.HasValue && budget == fixedFee)
            {
                _ = TryDropChange(builder);
            }
            if (RedeemerUnits(builder.Redeemers).Any() && builder.CollateralInputs is null && availableInputs is { Count: > 0 }
                && !TrySelectCollateral(builder, 0, availableInputs, []))
            {
                throw new InvalidOperationException("Insufficient collateral funds.");
            }

            ulong? earlier = null, later = null; // the fee the last two unbalanced rounds needed
            int limit = (availableInputs?.Count ?? 0) + 3;
            for (int round = 0; round < limit; round++)
            {
                FeeResult fee = PriceStructure(builder, resolutions, new FeeInputs(Budget: budget, FixedFee: fixedFee), mockWitnessFee, out _);
                if (fee.Status == FeeStatus.Balanced)
                {
                    builder.ChangeFee = budget.HasValue ? fee.Fee : null;
                    return builder;
                }
                (earlier, later) = (later, fee.FeeHint);
                RejectFixedFee(fee);
                bool changed = fee.Status.HasFlag(FeeStatus.SpendingShort) && TryDropChange(builder, fixedFee);
                if (fee.Status.HasFlag(FeeStatus.CollateralShort) && availableInputs is { Count: > 0 })
                {
                    // A round that dropped the change asked at the fee of the body that had it: taking collateral whole waits for a round short of collateral alone.
                    changed |= TrySelectCollateral(builder, fixedFee ?? fee.FeeHint, availableInputs, changed ? null : []);
                }
                if (!changed)
                {
                    throw InsufficientFunds(fee, $"from {Counted(builder.Inputs.Count, "input")}");
                }
            }
            throw DidNotSettle(earlier, later, fixedFee);
        }
        catch
        {
            _ = builder.ReplaceOutputs(outputs);
            builder.ChangeOutputIndex = changeIndex;
            builder.ChangeFee = changeFee;
            builder.ChangeParts = changeParts;
            throw;
        }
    }

    internal static FeeResult PriceStructure(TransactionBuilder builder, IReadOnlyCollection<ResolvedInput>? resolutions,
        FeeInputs inputs, int minimumKeys, out Transaction result)
    {
        FeeResult solved = FeeSolver.Solve(PrepareStructure(builder, resolutions, inputs, minimumKeys));
        result = default;
        if (solved.Status != FeeStatus.Balanced)
        {
            return solved;
        }
        _ = builder.SetFee(solved.Fee);
        if (builder.ChangeOutputIndex is { } index)
        {
            List<TransactionOutput> outputs = [.. builder.Outputs];
            outputs[index] = ChangeCoin(outputs[index], solved.Change);
            _ = builder.ReplaceOutputs(outputs);
        }
        if (builder.CollateralInputs is { Count: > 0 } && builder.CollateralReturn is { } returned
            && (resolutions is not null || builder.TotalCollateral.HasValue))
        {
            _ = builder.SetTotalCollateral(solved.TotalCollateral).SetCollateralReturn(ChangeCoin(returned, solved.CollateralReturn));
        }
        result = builder.BuildInEra();
        FeeSolver.Check(result, solved);
        return solved;
    }

    internal static FeeDraft PrepareStructure(TransactionBuilder builder, IReadOnlyCollection<ResolvedInput>? resolutions,
        FeeInputs inputs, int minimumKeys)
    {
        ProtocolParams pp = builder.ProtocolParams ?? throw new InvalidOperationException("Pricing requires protocol parameters.");
        WitnessRequirements requirements = resolutions is null ? new() : WitnessRequirements.FromBuilder(builder, resolutions);
        ulong referenceSize = resolutions is null ? 0 : FeeEngine.ReferenceScriptSize(builder.Inputs, builder.ReferenceInputs ?? [], resolutions);
        ulong? collateral = builder.CollateralInputs is { Count: > 0 } collateralInputs
            ? resolutions is not null ? SumCoins(collateralInputs.Select(input => Resolve(input, resolutions)))
                : builder.TotalCollateral is { } total ? checked(total + (builder.CollateralReturn is { } returnedOutput ? returnedOutput.Amount.Lovelace : 0)) : null
            : null;
        if (builder.ChangeOutputIndex is null && inputs.Budget.HasValue && inputs.FixedFee.HasValue && inputs.Budget != inputs.FixedFee)
        {
            throw new InvalidOperationException("Without change the fixed fee must consume the spending budget.");
        }
        if (collateral is { } balance && !builder.CollateralReturn.HasValue && builder.TotalCollateral.HasValue)
        {
            _ = builder.SetTotalCollateral(balance);
        }
        else if (collateral.HasValue && builder.CollateralReturn.HasValue && !builder.TotalCollateral.HasValue)
        {
            // The ledger makes the total optional, but a return is priced with one: PriceStructure writes the total it solves.
            _ = builder.SetTotalCollateral(0);
        }
        (Transaction draft, ulong signingDelta) = builder.BuildDraft(requirements, minimumKeys);
        return FeeSolver.Prepare(draft, pp, inputs with
        {
            ChangeIndex = builder.ChangeOutputIndex,
            CollateralBalance = collateral,
            ReturnPresent = collateral.HasValue && builder.CollateralReturn.HasValue,
            ReferenceScriptSize = referenceSize,
            SigningDelta = signingDelta
        });
    }

    internal static ResolvedInput Resolve(TransactionInput input, IReadOnlyCollection<ResolvedInput> resolutions) => resolutions.FirstOrDefault(
        u => TxBuilder.InputComparer.Compare(u.Outref, input) == 0)
        ?? throw new InvalidOperationException($"Unresolved input {input.TransactionId}#{input.Index}.");

    internal static bool TryDropChange(TransactionBuilder builder, ulong? fixedFee = null)
    {
        if (fixedFee.HasValue || builder.ChangeParts > 0 || builder.ChangeOutputIndex is not { } index || builder.Outputs[index].Amount is not Lovelace)
        {
            return false;
        }
        RemoveChange(builder);
        return true;
    }

    private static void RemoveChange(TransactionBuilder builder)
    {
        if (builder.ChangeOutputIndex is { } index)
        {
            List<TransactionOutput> outputs = [.. builder.Outputs];
            outputs.RemoveRange(index - builder.ChangeParts, builder.ChangeParts + 1);
            _ = builder.ReplaceOutputs(outputs);
            builder.ChangeOutputIndex = null;
        }
    }

    internal static void RejectFixedFee(FeeResult fee)
    {
        if (fee.Status.HasFlag(FeeStatus.FixedFeeTooLow))
        {
            throw new InvalidOperationException($"Fixed fee is below its required fee of {fee.RequiredAtFixedFee} lovelace.");
        }
    }

    // What is still short, or that no UTxO exists when nothing is short; counts says how many UTxOs the site had.
    internal static InvalidOperationException InsufficientSpending(OutputValue? deficit, string counts) => new(deficit is { } shortfall
        ? $"Insufficient spending funds: short {Describe(shortfall)} {counts}."
        : "Insufficient spending funds: no UTxO available to spend.");

    internal static InvalidOperationException InsufficientFunds(FeeResult fee, string counts) => fee.Status.HasFlag(FeeStatus.SpendingShort)
        ? InsufficientSpending(Lovelace.Create(fee.SpendingRequest), counts) : new("Insufficient collateral funds.");

    // The fee the last two unbalanced rounds needed (the fee at the widest outputs), or the fixed fee that no round balanced at.
    internal static InvalidOperationException DidNotSettle(ulong? earlier, ulong? later, ulong? fixedFee = null) => new((fixedFee, earlier, later) switch
    {
        ({ } fee, _, _) => $"Fee structure did not settle at the fixed fee of {fee} lovelace.",
        (_, { } first, { } last) => $"Fee structure did not settle: the needed fee went from {first} to {last} lovelace.",
        (_, _, { } only) => $"Fee structure did not settle: the needed fee was {only} lovelace.",
        _ => "Fee structure did not settle."
    });

    // The error for a spending input that a builder holds twice: it would be written into the body twice.
    internal static InvalidOperationException DuplicateInput(TransactionInput input) => new($"Duplicate spending input {input.TransactionId}#{input.Index}.");

    // "{n} lovelace and {k} tokens: {policy}.{asset} {amount}, ..." (the first three tokens) for a shortfall; the lovelace is left out when only tokens are short.
    private static string Describe(OutputValue shortfall)
    {
        string lovelace = $"{shortfall.Lovelace} lovelace";
        if (shortfall is not LovelaceWithMultiAsset assets)
        {
            return lovelace;
        }
        List<string> tokens = [.. assets.MultiAsset.Value.SelectMany(policy => policy.Value.Value.Select(asset => $"{policy.Key}.{Convert.ToHexStringLower(asset.Key.Span)} {asset.Value}"))];
        string described = $"{Counted(tokens.Count, "token")}: {string.Join(", ", tokens.Take(3))}";
        return shortfall.Lovelace == 0 ? described : $"{lovelace} and {described}";
    }

    // "1 UTxO", "3 UTxOs".
    internal static string Counted(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    internal static void AddPlaceholders(TransactionBuilder builder, WitnessRequirements requirements, int minimumKeys)
    {
        byte[] signature = new byte[64];
        int keys = Math.Max(minimumKeys, requirements.VKeyHashes.Count);
        for (int i = 0; i < keys; i++)
        {
            byte[] key = new byte[32];
            BinaryPrimitives.WriteInt32LittleEndian(key, i);
            _ = builder.AddVKeyWitness(VKeyWitness.Create(key, signature));
        }
        for (int i = 0; i < requirements.BootstrapAttributes.Count; i++)
        {
            byte[] key = new byte[32];
            BinaryPrimitives.WriteInt32LittleEndian(key, i);
            _ = builder.AddBootstrapWitness(BootstrapWitness.Create(key, signature, new byte[32], requirements.BootstrapAttributes[i]));
        }
    }

    internal static TransactionOutput ChangeCoin(TransactionOutput output, ulong coin) => WithAmount(output,
        output.Amount is LovelaceWithMultiAsset assets ? LovelaceWithMultiAsset.Create(coin, assets.MultiAsset) : Lovelace.Create(coin));

    private static ulong SumCoins(IEnumerable<ResolvedInput> inputs) => inputs.Aggregate(0UL, (sum, input) => checked(sum + input.Output.Amount.Lovelace));

    /// <summary>
    /// Evaluates Plutus scripts in the transaction and writes the units each redeemer needs.
    /// The scripts run on the transaction as the builder holds it, so call <see cref="CalculateFee"/> before this, which adds the change output and the fee that a script may read, and again after it.
    /// After the last CalculateFee the fee and the change differ from those the scripts were measured on, so a script that reads either exactly is evaluated once more, and priced again if its units change; <see cref="TxBuilder"/> does so until the units settle.
    /// When the units change, the script data hash, made from the old units, is cleared: the second call makes the hash and the fee again.
    /// </summary>
    /// <exception cref="SlotConversionException">A validity bound is outside <paramref name="slotConfig"/>, or there is a bound and no <paramref name="slotConfig"/>.</exception>
    /// <exception cref="InvalidOperationException">A script fails or needs more than the maximum execution units of the protocol parameters (the inner exception is a <see cref="Plutus.Cek.BudgetExceededException"/>), the transaction has a redeemer and the parameters name no maximum, or a V3 script has bytes after its program or runs where an input is also a reference input (each a <see cref="TransactionRuleException"/>).</exception>
    /// <exception cref="ArgumentOutOfRangeException">The parameters name a protocol version below 9, before Conway.</exception>
    public static TransactionBuilder Evaluate(this TransactionBuilder builder, List<ResolvedInput> utxos, SlotNetworkConfig? slotConfig)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(utxos);

        ConwayTransactionBody body = builder.BuildBody();
        PostAlonzoTransactionWitnessSet witnessSet = builder.BuildWitnessSet();

        // Source the cost model from the provider's protocol params. Scripts run at the parameters' protocol version (11 when there are none):
        // the evaluator falls back to its baked-in latest PlutusV3 model only for a V3 script at version 11, so parameters that name another version must carry the cost models.
        IReadOnlyList<Plutus.VM.Models.EvaluationResult> evalResult =
            ScriptContextBuilder.EvaluateTx(
                body, witnessSet, utxos, slotConfig, builder.ProtocolParams?.CostModelsForScriptLanguage, EvaluatorVersion(builder.ProtocolParams),
                budget: builder.Redeemers is { } ? EvaluatorBudget(builder.ProtocolParams) : null);

        if (UpdateRedeemersWithEvalResults(builder, evalResult))
        {
            // The hash was made from the old units, as the fee was; CalculateFee makes both again.
            _ = builder.SetScriptDataHashBytes(null);
        }

        return builder;
    }

    /// <summary>The protocol version scripts run at: the parameters' major version, or the evaluator's default when they name none. A version above int.MaxValue is passed as int.MaxValue, which the evaluator refuses as unsupported.</summary>
    internal static int EvaluatorVersion(ProtocolParams? pp) =>
        pp?.ProtocolVersion is { } version ? (int)Math.Min(version.Major, int.MaxValue) : Plutus.VM.EvalTx.Evaluator.LatestProtocolVersion;

    /// <summary>The budget each script runs with: the parameters' maximum execution units, which the ledger's estimator gives every script (cardano-ledger 95b369053f, Alonzo/Plutus/Evaluate.hs:352, :380-389). Mapped by name, never capped; a part above the signed 64-bit range the ledger reads (Plutus/ExUnits.hs:209-225) is refused.</summary>
    internal static Plutus.Types.ExBudget EvaluatorBudget(ProtocolParams? pp) => pp?.MaxTxExUnits switch
    {
        null => throw new InvalidOperationException("The protocol parameters name no maximum execution units; a script is not run without them."),
        { } maximum when maximum.Mem > long.MaxValue || maximum.Steps > long.MaxValue =>
            throw new InvalidOperationException("The protocol parameters' maximum execution units are above the ledger's limit of 9223372036854775807."),
        { } maximum => new Plutus.Types.ExBudget(Cpu: (long)maximum.Steps, Mem: (long)maximum.Mem)
    };

    /// <summary>
    /// Computes and sets the script data hash on the builder from its redeemers and datums and the languages of <paramref name="scripts"/>,
    /// which are the Plutus scripts the transaction runs. With no redeemers, no witness datums and no Plutus script the ledger expects no hash, and none is set.
    /// </summary>
    public static TransactionBuilder ComputeAndSetScriptDataHash(this TransactionBuilder builder, List<Script> scripts)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(scripts);
        int languages = 0;
        foreach (Script script in scripts)
        {
            int version = script.Version();
            if (version > 0)
            {
                languages |= 1 << (version - 1);
            }
        }
        DijkstraTransactionWitnessSet ws = builder.BuildWitnesses();
        if (languages == 0 && builder.Redeemers is not { } && ws.PlutusDataSet is not { Count: > 0 })
        {
            return builder;
        }
        byte[] views = LanguageViews(builder.ProtocolParams?.CostModelsForScriptLanguage, languages);
        return builder.SetScriptDataHashBytes(DataHashUtil.CalculateScriptDataHash(builder.Redeemers ?? RedeemerMap.Create([]), ws.PlutusDataSet, views));
    }

    // The callers' fast path: a hash follows redeemers beside scripts, or witness datums without redeemers; a plain transfer has neither.
    internal static bool HasScriptData(TransactionBuilder builder, List<Script> scripts) =>
        RedeemerUnits(builder.Redeemers).Any() ? scripts.Count > 0 : builder.PlutusDataSet is { Count: > 0 };

    /// <summary>
    /// The map of language views the script data hash covers (cardano-ledger 95b369053f, Alonzo/PParams.hs:547-585); bit n-1 of <paramref name="languages"/> stands for Plutus Vn.
    /// A view from V2 on is {language id: its costs as a fixed-length list}, V1's is {h'00': its costs as an indefinite-length list, held in a byte string}.
    /// The map is definite and its keys run shorter first, so V1 comes last.
    /// </summary>
    internal static byte[] LanguageViews(CostMdls? models, int languages)
    {
        // The ledger hashes a view from V2 on as a fixed-length list; a decoded list (a node sends indefinite ones) would be written back as it came.
        byte[] latest = CborSerializer.Serialize(new CostMdls(
            null,
            (languages & 2) != 0 ? CborList.Create(Costs(models?.PlutusV2, 2)) : null,
            (languages & 4) != 0 ? CborList.Create(Costs(models?.PlutusV3, 3)) : null,
            (languages & 8) != 0 ? CborList.Create(Costs(models?.PlutusV4, 4)) : null));
        if ((languages & 1) == 0)
        {
            return latest;
        }
        if (latest[0] is not (0xa0 or 0xa1 or 0xa2 or 0xa3))
        {
            throw new InvalidOperationException("Unexpected map of language views.");
        }
        System.Buffers.ArrayBufferWriter<byte> entry = new();
        SAIB.Cbor.Serialization.CborWriter writer = new(entry);
        writer.WriteByteString([0]);
        writer.WriteByteString(CborSerializer.Serialize(CborList.Create(Costs(models?.PlutusV1, 1), isIndefinite: true)));
        return [(byte)(latest[0] + 1), .. latest.AsSpan(1), .. entry.WrittenSpan];
    }

    private static CborList<long> Costs(CborList<long>? costs, int version) =>
        costs ?? throw new InvalidOperationException($"The protocol parameters have no Plutus V{version} cost model.");

    /// <summary>Computes the auxiliary-data hash without building a transaction body.</summary>
    public static TransactionBuilder ComputeAndSetAuxDataHash(this TransactionBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.BuildAuxiliaryData() is { } aux)
        {
            _ = builder.SetAuxiliaryDataHashBytes(Wallet.Utils.HashUtil.Blake2b256(CborSerializer.Serialize(aux)));
        }
        return builder;
    }

    /// <summary>
    /// Selects collateral inputs and builds a collateral return output.
    /// </summary>
    internal static bool TrySelectCollateral(TransactionBuilder builder, ulong fee, List<ResolvedInput> availableInputs, List<ResolvedInput>? spentInputs = null)
    {
        // A UTxO the pool names twice is one candidate: the collateral is a set, and its coin counts once. Only a UTxO that a key locks is a
        // candidate: the ledger takes no collateral at a script's address.
        List<ResolvedInput> candidates = [.. TxBuilder.DistinctInputs(availableInputs).Where(u => (u.Output.Address.Span[0] & 0x10) == 0)];
        // Prefer ADA-only UTxOs, falling back to the full pool (including token-bearing UTxOs) when needed.
        List<ResolvedInput> adaOnlyInputs = [.. candidates.Where(u => u.Output.Amount is Lovelace)];
        if (adaOnlyInputs.Count > 0 && TryPickCollateral(builder, fee, adaOnlyInputs, out bool changed))
        {
            return changed;
        }
        if (adaOnlyInputs.Count < candidates.Count && TryPickCollateral(builder, fee, candidates, out bool fallbackChanged))
        {
            return fallbackChanged;
        }
        // Only when the pool alone does not suffice do the spent inputs join it, chosen the same way: the ledger lets collateral and spent inputs overlap.
        // Last, when no choice leaves a return over its minimum, ADA alone is taken whole as the total collateral, which the ledger allows; collateral with tokens
        // needs its return. With null it waits for a later round, which may yet leave a return with the spent inputs or at a lower fee.
        return spentInputs is { Count: > 0 } ? TrySelectCollateral(builder, fee, [.. candidates, .. spentInputs], [])
            : spentInputs is not null && TryPickCollateral(builder, fee, adaOnlyInputs, out bool wholeChanged, whole: true) && wholeChanged;
    }

    private static bool TryPickCollateral(
        TransactionBuilder builder, ulong fee, List<ResolvedInput> collateralCandidates, out bool changed, bool whole = false)
    {
        changed = false;
        ulong totalCollateral = FeeEngine.RequiredCollateral(fee, FeeEngine.Parameter(builder.ProtocolParams?.CollateralPercentage, nameof(ProtocolParams.CollateralPercentage)));
        ulong cost = FeeEngine.Parameter(builder.ProtocolParams?.AdaPerUTxOByte, nameof(ProtocolParams.AdaPerUTxOByte));
        int maxCollateralInputs = (int)(builder.ProtocolParams?.MaxCollateralInputs ?? 3);

        List<ResolvedInput> selected = [];
        foreach (ResolvedInput candidate in collateralCandidates
            .OrderByDescending(u => u.Output.Amount.Lovelace)
            .Take(maxCollateralInputs))
        {
            selected.Add(candidate);
            ulong totalCollateralLovelace = SumCoins(selected);
            if (totalCollateralLovelace < totalCollateral)
            {
                continue;
            }

            ulong returnLovelace = totalCollateralLovelace - totalCollateral;
            NetValue value = new();
            foreach (ResolvedInput input in selected)
            {
                value.Add(input.Output.Amount, 1);
            }

            OutputValue returnValue = OutputValue.FromPolicyMap(returnLovelace, value.Tokens(1));

            TransactionOutput returnOutput = new OutputBuilder(selected[0].Output.Address.ToArray(), returnValue).Build();
            if (!whole && returnLovelace < FeeEngine.MinLovelace(returnOutput, cost))
            {
                continue;
            }

            if (builder.CollateralReturn.HasValue != whole && builder.CollateralInputs is { } original
                && original.Count == selected.Count
                && original.Zip(selected).All(pair => TxBuilder.InputComparer.Compare(pair.First, pair.Second.Outref) == 0))
            {
                return true;
            }
            _ = whole ? builder.ClearCollateral().ClearCollateralReturn().SetTotalCollateral(totalCollateralLovelace)
                : builder.ClearCollateral().SetTotalCollateral(totalCollateral).SetCollateralReturn(returnOutput);
            foreach (ResolvedInput input in selected)
            {
                _ = builder.AddCollateral(input.Outref);
            }
            changed = true;
            return true;
        }

        return false;
    }

    /// <summary>Replaces change with the net surplus and returns its coin and any shortfall. The tokens that one output may not hold go to outputs of their own right before the change.</summary>
    internal static (ulong Budget, OutputValue? Deficit) BuildChangeOutput(
        TransactionBuilder builder, List<ResolvedInput> resolvedInputs, string changeAddress,
        HashSet<PoolId>? registeredPools = null)
    {
        RemoveChange(builder);

        NetValue net = Net(builder, resolvedInputs, registeredPools);
        int parts = 0;
        while (net.Side(1) is { } change)
        {
            if (builder.ProtocolParams is { MaxValueSize: { } maximum } pp && IsOversized(change, maximum, pp.MinFeeB ?? 0))
            {
                TransactionOutput part = ChangePart(net, changeAddress, maximum, pp.AdaPerUTxOByte);
                net.Add(part.Amount, -1);
                _ = builder.AddOutputInternal(part, isChange: false);
                parts++;
                continue;
            }
            TransactionOutput output = new OutputBuilder(changeAddress, change).Build();
            _ = builder.AddOutputInternal(output, isChange: true);
            builder.ChangeParts = parts;
            return (change.Lovelace, net.Side(-1));
        }
        return (0, net.Side(-1));
    }

    // The ledger refuses an output whose value is over maxValueSize (OutputTooBigUTxO, Alonzo Utxo.hs:425-444). A coin of nine bytes counts as five here
    // when even the parameters' least fee, which the fee priced later never undercuts, takes it under 2^32: a change that then fits stays one output.
    private static bool IsOversized(OutputValue change, ulong maximum, ulong leastFee) => change is LovelaceWithMultiAsset
        && TransactionValidator.ValueSize(change) - (change.Lovelace > uint.MaxValue && change.Lovelace - uint.MaxValue <= leastFee ? 4UL : 0UL) > maximum;

    // The first half of the tokens left over, or the first half of that half, until the value fits, in an output of their own with its least coin.
    private static TransactionOutput ChangePart(NetValue net, string changeAddress, ulong maximum, ulong? coinsPerUtxoByte)
    {
        List<(PolicyId Policy, ReadOnlyMemory<byte> Name, ulong Quantity)> tokens =
            [.. net.Tokens(1).SelectMany(policy => policy.Value.Select(token => (policy.Key, token.Key, token.Value)))];
        int count = tokens.Count;
        while (true)
        {
            count = (count + 1) / 2;
            NetValue half = new();
            foreach ((PolicyId policy, ReadOnlyMemory<byte> name, ulong quantity) in tokens.Take(count))
            {
                half.Add(policy, name, quantity);
            }
            TransactionOutput part = new OutputBuilder(changeAddress, half.Side(1)!.Value).Build(coinsPerUtxoByte);
            if (count == 1 || TransactionValidator.ValueSize(part.Amount) <= maximum)
            {
                return part;
            }
        }
    }

    internal static OutputValue? Shortfall(TransactionBuilder builder, List<ResolvedInput> inputs, ulong headroom)
    {
        NetValue net = Net(builder, inputs, null);
        net.Coin -= headroom;
        return net.Side(-1);
    }

    // What a deficit still lacks once every candidate left in the pool is added: the amount the developer must supply. Only a refusal asks.
    internal static OutputValue? Uncovered(OutputValue? deficit, List<ResolvedInput> pool)
    {
        NetValue net = new();
        if (deficit is { } lacking)
        {
            net.Add(lacking, -1);
        }
        foreach (ResolvedInput candidate in pool)
        {
            net.Add(candidate.Output.Amount, 1);
        }
        return net.Side(-1);
    }

    // Consumed minus produced, before the fee.
    private static NetValue Net(TransactionBuilder builder, List<ResolvedInput> inputs, HashSet<PoolId>? registeredPools)
    {
        NetValue net = new();
        foreach (ResolvedInput input in inputs)
        {
            net.Add(input.Output.Amount, 1);
        }
        foreach (TransactionOutput output in builder.Outputs)
        {
            net.Add(output.Amount, -1);
        }
        if (builder.Mint is { } mint)
        {
            foreach ((PolicyId policy, TokenBundleMint bundle) in mint.Value)
            {
                foreach ((ReadOnlyMemory<byte> name, long quantity) in bundle.Value)
                {
                    net.Add(policy, name, quantity);
                }
            }
        }
        if (builder.CurrentWithdrawals is { } withdrawals)
        {
            foreach (KeyValuePair<RewardAccount, ulong> withdrawal in withdrawals.Value)
            {
                net.Coin += withdrawal.Value;
            }
        }
        net.Coin += CertificateCoins(builder, registeredPools);
        if (builder.ProposalProcedures is { } proposals)
        {
            foreach (ProposalProcedure proposal in proposals)
            {
                net.Coin -= proposal.Deposit;
            }
        }
        net.Coin -= builder.Donation ?? 0;
        return net;
    }

    private static Int128 CertificateCoins(TransactionBuilder builder, HashSet<PoolId>? registeredPools)
    {
        Int128 coin = 0;
        HashSet<PoolId>? pools = null;
        foreach (Certificate certificate in builder.CertificatesList ?? [])
        {
            if (CertificateCredential.Pool(certificate) is { } pool)
            {
                pools ??= [.. registeredPools ?? []];
                if (!pools.Add(pool.Operator))
                {
                    continue;
                }
            }
            ulong keyDeposit = certificate is StakeRegistration or StakeDeregistration
                ? FeeEngine.Parameter(builder.ProtocolParams?.KeyDeposit, nameof(ProtocolParams.KeyDeposit)) : 0;
            ulong poolDeposit = certificate is PoolRegistration or PoolRegistrationWithBlsKey
                ? FeeEngine.Parameter(builder.ProtocolParams?.PoolDeposit, nameof(ProtocolParams.PoolDeposit)) : 0;
            coin += (Int128)certificate.GetRefund(keyDeposit) - certificate.GetDeposit(keyDeposit, poolDeposit);
        }
        return coin;
    }

    internal sealed class NetValue
    {
        private readonly Dictionary<PolicyId, Dictionary<ReadOnlyMemory<byte>, Int128>> _policies = [];
        public Int128 Coin { get; set; }

        public void Add(OutputValue value, int sign)
        {
            Coin += (Int128)value.Lovelace * sign;
            if (value is LovelaceWithMultiAsset assets)
            {
                foreach ((PolicyId policy, TokenBundleOutput bundle) in assets.MultiAsset.Value)
                {
                    foreach ((ReadOnlyMemory<byte> name, ulong quantity) in bundle.Value)
                    {
                        Add(policy, name, (Int128)quantity * sign);
                    }
                }
            }
        }

        public void Add(PolicyId policy, ReadOnlyMemory<byte> name, Int128 quantity)
        {
            if (!_policies.TryGetValue(policy, out Dictionary<ReadOnlyMemory<byte>, Int128>? bundle))
            {
                bundle = [with(ReadOnlyMemoryComparer.Instance)];
                _policies.Add(policy, bundle);
            }
            bundle[name] = bundle.GetValueOrDefault(name) + quantity;
        }

        public Dictionary<PolicyId, Dictionary<ReadOnlyMemory<byte>, ulong>> Tokens(int sign)
        {
            Dictionary<PolicyId, Dictionary<ReadOnlyMemory<byte>, ulong>> policies = [];
            foreach ((PolicyId policy, Dictionary<ReadOnlyMemory<byte>, Int128> bundle) in _policies)
            {
                Dictionary<ReadOnlyMemory<byte>, ulong>? tokens = null;
                foreach ((ReadOnlyMemory<byte> name, Int128 quantity) in bundle)
                {
                    if (Int128.Sign(quantity) == sign)
                    {
                        tokens ??= [with(ReadOnlyMemoryComparer.Instance)];
                        tokens.Add(name, checked((ulong)(quantity * sign)));
                    }
                }
                if (tokens is not null)
                {
                    policies.Add(policy, tokens);
                }
            }
            return policies;
        }

        public OutputValue? Side(int sign)
        {
            ulong coin = Int128.Sign(Coin) == sign ? checked((ulong)(Coin * sign)) : 0;
            Dictionary<PolicyId, Dictionary<ReadOnlyMemory<byte>, ulong>> tokens = Tokens(sign);
            return coin == 0 && tokens.Count == 0 ? null : OutputValue.FromPolicyMap(coin, tokens);
        }
    }

    internal static IEnumerable<(int Tag, ulong Index, ulong Mem, ulong Steps)> RedeemerUnits(Redeemers? redeemers) => redeemers is { } present
        ? present switch
        {
            RedeemerMap map => map.Value.Select(entry => (entry.Key.Tag, entry.Key.Index, entry.Value.ExUnits.Mem, entry.Value.ExUnits.Steps)),
            RedeemerList list => list.Value.Select(entry => (entry.Tag, entry.Index, entry.ExUnits.Mem, entry.ExUnits.Steps)),
            null => throw CborUnionWire.Uninitialized(nameof(Redeemers))
        }
        : [];

    internal static bool UpdateRedeemersWithEvalResults(
        TransactionBuilder builder, IReadOnlyList<Plutus.VM.Models.EvaluationResult> evalResult)
    {
        Dictionary<(int, ulong), ExUnits> evaluated = [];
        foreach (Plutus.VM.Models.EvaluationResult result in evalResult)
        {
            if (!evaluated.TryAdd((result.RedeemerTag, result.Index), ExUnits.Create(result.ExUnits.Mem, result.ExUnits.Steps)))
            {
                throw new InvalidOperationException($"Duplicate evaluated redeemer ({result.RedeemerTag}, {result.Index}).");
            }
        }
        bool changed = false;
        Redeemers? updated = builder.Redeemers is { } present
            ? present switch
            {
                RedeemerList list => UpdateList(list),
                RedeemerMap map => RedeemerMap.Create(CborMap<RedeemerKey, RedeemerValue>.Create(map.Value.Select(entry => KeyValuePair.Create(
                    entry.Key, RedeemerValue.Create(entry.Value.Data, Take(entry.Key.Tag, entry.Key.Index, entry.Value.ExUnits)))))),
                null => throw CborUnionWire.Uninitialized(nameof(Redeemers))
            }
            : null;
        if (evaluated.Count != 0)
        {
            throw new InvalidOperationException($"Unknown evaluated redeemer {evaluated.Keys.First()}.");
        }
        if (changed && updated is { } redeemers)
        {
            _ = builder.WriteRedeemers(redeemers);
        }
        return changed;

        RedeemerList UpdateList(RedeemerList list)
        {
            List<RedeemerEntry> updates = [.. ScriptContextBuilder.EffectiveListRedeemers(list).Select(entry =>
                RedeemerEntry.Create(entry.Tag, entry.Index, entry.Data, Take(entry.Tag, entry.Index, entry.ExUnits)))];
            changed |= updates.Count != list.Value.Count;
            return RedeemerList.Create(updates);
        }

        ExUnits Take(int tag, ulong index, ExUnits old)
        {
            if (!evaluated.Remove((tag, index), out ExUnits units))
            {
                throw new InvalidOperationException($"Missing evaluated redeemer ({tag}, {index}).");
            }
            changed |= units.Mem != old.Mem || units.Steps != old.Steps;
            return units;
        }
    }

    private static TransactionOutput WithAmount(TransactionOutput output, OutputValue newValue) => output switch
    {
        AlonzoTransactionOutput alonzo => AlonzoTransactionOutput.Create(
            alonzo.Address, newValue, alonzo.DatumHash),
        PostAlonzoTransactionOutput postAlonzo => PostAlonzoTransactionOutput.Create(
            postAlonzo.Address, newValue, postAlonzo.Datum, postAlonzo.ScriptRef),
        ByronTxOut => throw new InvalidOperationException("Unsupported transaction output type: ByronTxOut"),
        null => throw CborUnionWire.Uninitialized(nameof(TransactionOutput))
    };
}
