using Chrysalis.Plutus.Cek;
using Chrysalis.Plutus.Flat;
using Chrysalis.Plutus.Types;
using Chrysalis.Plutus.VM.Models;

namespace Chrysalis.Plutus.VM.EvalTx;

/// <summary>
/// Evaluator for Plutus scripts. Operates on raw bytes only — no Codec/Wallet dependencies.
/// Chrysalis.Tx is responsible for CBOR deserialization and stitching transaction context.
/// A budget bounds the units a script is charged, and the lists, data and values it makes take memory by what it pays for.
/// </summary>
public static class Evaluator
{
    /// <summary>The protocol version of the current networks and the default of <c>ScriptContextBuilder.EvaluateTx</c>: 11.
    /// <c>EvaluateScript</c> also accepts 12 (Dijkstra) with the rules of plutus 1.73.0.0 (node 12.0.0); they are experimental and can change until mainnet enters the Dijkstra era.
    /// Protocol version 12 and Plutus V4 are experimental and follow the node's pinned Plutus; batch 7 builtins are present but not yet enabled on mainnet.</summary>
    public const int LatestProtocolVersion = Availability.VanRossem;

    /// <summary>
    /// Evaluates a single Flat-encoded Plutus script with CBOR-encoded PlutusData arguments.
    /// This is the core evaluation primitive.
    /// </summary>
    /// <param name="scriptBytes">Flat-encoded script bytes (inner script, not the CBOR-wrapped outer layer).</param>
    /// <param name="argumentsCbor">CBOR-encoded PlutusData arguments (e.g. datum, redeemer, script context).</param>
    /// <param name="plutusVersion">Plutus language version of the script: 1 to 4. Plutus V4 is experimental and only at protocol version 12; it follows the node's pinned Plutus.</param>
    /// <param name="protocolVersion">Major protocol version to evaluate at.</param>
    /// <param name="costModel">Flat cost-model array for the script's language, from the network's protocol parameters, where a governance vote can change it. Null is allowed only for Plutus V3 at protocol version 11 (<see cref="LatestProtocolVersion"/>) and prices the script with the model compiled into the library, which can fall behind the network's.</param>
    /// <param name="budget">Enforced: the script fails with BudgetExceededException when either part falls below zero. Leave it out to measure with no limit: a script that does not end then never returns.
    /// For a script you do not know, give the network's maximum units: the protocol parameters' <c>MaxTxExUnits</c> (an <c>ExUnits</c>) as <c>new ExBudget(Cpu: (long)maximum.Steps, Mem: (long)maximum.Mem)</c>, where <c>maximum</c> is that value and both its parts fit a signed 64-bit integer.</param>
    /// <exception cref="BudgetExceededException">A charge took CPU or memory below zero.</exception>
    /// <returns>The execution units the script consumed.</returns>
    /// <exception cref="InvalidReturnValueException">
    /// A Plutus V3 or V4 script returned a value other than built-in unit.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">The Plutus language is not 1–4, or the protocol version is negative.</exception>
    /// <exception cref="NotSupportedException">The protocol version is above 12.</exception>
    /// <exception cref="ArgumentNullException">An argument is null, or the language and protocol version require a cost model.</exception>
    /// <exception cref="InvalidOperationException">The Flat bytes are malformed or do not end after their filler, an argument's CBOR is not one PlutusData item with nothing after it, or the language or a decoded term is unavailable.</exception>
    /// <exception cref="UnboundVariableException">
    /// The script has a variable no enclosing lambda binds; the node refuses it before running it. Before protocol version 12, one inside <c>constr</c> or <c>case</c> is not refused and fails only when evaluated.
    /// </exception>
    /// <exception cref="EvaluationException">The Plutus Core version is unavailable or the script failed during evaluation.</exception>
    public static ExUnitsResult EvaluateScript(
        byte[] scriptBytes,
        IReadOnlyList<byte[]> argumentsCbor,
        int plutusVersion,
        int protocolVersion,
        IReadOnlyList<long>? costModel = null,
        ExBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(scriptBytes);
        ArgumentNullException.ThrowIfNull(argumentsCbor);

        (Term<DeBruijn> term, CostModel model, Caser caser) = Load(scriptBytes, plutusVersion, protocolVersion, costModel);

        // Apply each CBOR-encoded argument as (con data ...)
        foreach (byte[] argCbor in argumentsCbor)
        {
            UplcData data = UplcData.FromCbor(argCbor);
            term = new ApplyTerm<DeBruijn>(term, new ConstTerm<DeBruijn>(new DataConstant(data)));
        }

        return Run(term, model, plutusVersion, budget, caser);
    }

    /// <summary>
    /// Evaluates a single Flat-encoded Plutus script with VM UplcData arguments directly.
    /// Avoids CBOR round-trip when arguments are already in VM representation.
    /// </summary>
    /// <param name="scriptBytes">Flat-encoded script bytes.</param>
    /// <param name="arguments">VM UplcData arguments (datum, redeemer, script context).</param>
    /// <param name="plutusVersion">Plutus language version of the script: 1 to 4. Plutus V4 is experimental and only at protocol version 12; it follows the node's pinned Plutus.</param>
    /// <param name="protocolVersion">Major protocol version to evaluate at.</param>
    /// <param name="costModel">Flat cost-model array for the script's language, from the network's protocol parameters, where a governance vote can change it. Null is allowed only for Plutus V3 at protocol version 11 (<see cref="LatestProtocolVersion"/>) and prices the script with the model compiled into the library, which can fall behind the network's.</param>
    /// <param name="budget">Enforced: the script fails with BudgetExceededException when either part falls below zero. Leave it out to measure with no limit: a script that does not end then never returns.
    /// For a script you do not know, give the network's maximum units: the protocol parameters' <c>MaxTxExUnits</c> (an <c>ExUnits</c>) as <c>new ExBudget(Cpu: (long)maximum.Steps, Mem: (long)maximum.Mem)</c>, where <c>maximum</c> is that value and both its parts fit a signed 64-bit integer.</param>
    /// <exception cref="BudgetExceededException">A charge took CPU or memory below zero.</exception>
    /// <returns>The execution units the script consumed.</returns>
    /// <exception cref="InvalidReturnValueException">
    /// A Plutus V3 or V4 script returned a value other than built-in unit.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">The Plutus language is not 1–4, or the protocol version is negative.</exception>
    /// <exception cref="NotSupportedException">The protocol version is above 12.</exception>
    /// <exception cref="ArgumentNullException">An argument is null, or the language and protocol version require a cost model.</exception>
    /// <exception cref="InvalidOperationException">The Flat bytes are malformed or do not end after their filler, or the language or a decoded term is unavailable.</exception>
    /// <exception cref="UnboundVariableException">
    /// The script has a variable no enclosing lambda binds; the node refuses it before running it. Before protocol version 12, one inside <c>constr</c> or <c>case</c> is not refused and fails only when evaluated.
    /// </exception>
    /// <exception cref="EvaluationException">The Plutus Core version is unavailable or the script failed during evaluation.</exception>
    public static ExUnitsResult EvaluateScript(
        byte[] scriptBytes,
        IReadOnlyList<UplcData> arguments,
        int plutusVersion,
        int protocolVersion,
        IReadOnlyList<long>? costModel = null,
        ExBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(scriptBytes);
        ArgumentNullException.ThrowIfNull(arguments);

        (Term<DeBruijn> term, CostModel model, Caser caser) = Load(scriptBytes, plutusVersion, protocolVersion, costModel);

        foreach (UplcData arg in arguments)
        {
            term = new ApplyTerm<DeBruijn>(term, new ConstTerm<DeBruijn>(new DataConstant(arg)));
        }

        return Run(term, model, plutusVersion, budget, caser);
    }

    internal static ExUnitsResult Run(Term<DeBruijn> applied, CostModel model, int plutusVersion, ExBudget? budget, Caser caser = Caser.Full)
    {
        CekMachine machine = new(budget, model, caser);
        try
        {
            CekValue value = machine.RunValue(applied);
            ValidateReturnValue(value, plutusVersion);
        }
        catch (EvaluationException failure)
        {
            failure.Traces = TracesOf(applied, model, budget, caser);
            throw;
        }
        return UsedUnits(budget ?? ExBudget.Unlimited, machine.RemainingBudget);
    }

    // A script that failed runs once more with the machine's debug state on, which keeps what its trace calls said; a run that succeeds never pays for it.
    private static IReadOnlyList<string> TracesOf(Term<DeBruijn> applied, CostModel model, ExBudget? budget, Caser caser)
    {
        CekMachine rerun = new CekMachine(budget, model, caser).EnableDebugCounters();
        try
        {
            _ = rerun.RunValue(applied);
        }
        catch (EvaluationException)
        {
            // the same failure again: only the traces it left are wanted
        }
        return rerun.Traces;
    }

    internal static ExUnitsResult UsedUnits(ExBudget initial, ExBudget remaining) => new(
        Mem: (ulong)Math.Max(0, SatMath.Sub(initial.Mem, remaining.Mem)),
        Steps: (ulong)Math.Max(0, SatMath.Sub(initial.Cpu, remaining.Cpu)));

    private static (Term<DeBruijn>, CostModel, Caser) Load(byte[] scriptBytes, int plutusVersion, int protocolVersion, IReadOnlyList<long>? costModel)
    {
        Availability.Check(plutusVersion, protocolVersion);
        CostModel model = costModel is not null
            ? CostModelLoader.FromFlat(costModel, plutusVersion, Availability.VariantFor(plutusVersion, protocolVersion))
            : plutusVersion == 3 && protocolVersion == Availability.VanRossem
                ? CostModel.LatestV3
                : throw new ArgumentNullException(nameof(costModel), "A cost model is required except for Plutus V3 at protocol version 11.");
        Term<DeBruijn> term = FlatDecoder.DecodeProgramCore(scriptBytes, Availability.Builtins(plutusVersion, protocolVersion), Availability.DecodeLimits(protocolVersion), out ProgramVersion version);
        if (!Availability.HasProgramVersion(plutusVersion, protocolVersion, version))
        {
            throw new EvaluationException($"Plutus Core {version} is not available for Plutus V{plutusVersion} at protocol version {protocolVersion}.");
        }

        if (!IsClosed(term, 0, protocolVersion >= Availability.Dijkstra))
        {
            throw new UnboundVariableException();
        }
        return (term, model, Availability.CaserFor(protocolVersion, version));
    }

    // Upstream's scope check (Check/Scope.hs:16-72; Common/Eval.hs:131-134 at 1.73.0.0): a variable must be bound by an
    // enclosing lambda, index 1 to the depth. Before protocol version 12 constr and case are not looked into (full is
    // false), so a variable there fails only if it is evaluated. Flat decodes every binder as 0 (FlatDecoder.Close).
    internal static bool IsClosed(Term<DeBruijn> term, int depth, bool full)
    {
        PooledStack<(Term<DeBruijn> Term, int Depth)> pending = default;
        bool rented = false;
        try
        {
            while (true)
            {
                switch (term)
                {
                    case VarTerm<DeBruijn> variable:
                        if (variable.Name.Index < 1 || variable.Name.Index > depth)
                        {
                            return false;
                        }

                        break;
                    case LambdaTerm<DeBruijn> lambda:
                        term = lambda.Body;
                        depth++;
                        continue;
                    case DelayTerm<DeBruijn> delay:
                        term = delay.Body;
                        continue;
                    case ForceTerm<DeBruijn> force:
                        term = force.Body;
                        continue;
                    case ApplyTerm<DeBruijn> apply:
                        Push(apply.Argument);
                        term = apply.Function;
                        continue;
                    case ConstrTerm<DeBruijn> constr when full:
                        foreach (Term<DeBruijn> field in constr.Fields)
                        {
                            Push(field);
                        }

                        break;
                    case CaseTerm<DeBruijn> match when full:
                        foreach (Term<DeBruijn> branch in match.Branches)
                        {
                            Push(branch);
                        }

                        term = match.Scrutinee;
                        continue;
                    default:
                        break;
                }

                if (pending.Count == 0)
                {
                    return true;
                }

                (term, depth) = pending.Pop();
            }
        }
        finally
        {
            pending.Dispose();
        }

        void Push(Term<DeBruijn> next)
        {
            if (!rented)
            {
                pending = new(16);
                rented = true;
            }

            pending.Push((next, depth));
        }
    }

    private static void ValidateReturnValue(CekValue result, int plutusVersion)
    {
        if (plutusVersion is not (1 or 2) && result is not VConstant { Value: UnitConstant })
        {
            throw new InvalidReturnValueException();
        }
    }

    /// <summary>
    /// Evaluates a raw UPLC term directly (already parsed/decoded).
    /// Lowest-level API — no Flat decoding or argument application.
    /// Does not check scope; an unbound variable fails with <see cref="EvaluationException"/> when evaluated.
    /// Case on <c>Data.Constr</c> is available, as on plutus's default machine.
    /// Charges the Plutus V3 variant C costs of protocol versions 9 and 10 with the full case arm, so the units differ from <c>EvaluateScript</c> at protocol version 11.
    /// </summary>
    /// <param name="term">The UPLC term to evaluate.</param>
    /// <param name="budget">Enforced: the script fails with BudgetExceededException when either part falls below zero. Leave it out to measure with no limit: a script that does not end then never returns. The result term is built after the run and is not charged, so a result that repeats a shared value can take far more time and memory than the budget allows; <c>EvaluateScript</c> builds none.
    /// For a script you do not know, give the network's maximum units: the protocol parameters' <c>MaxTxExUnits</c> (an <c>ExUnits</c>) as <c>new ExBudget(Cpu: (long)maximum.Steps, Mem: (long)maximum.Mem)</c>, where <c>maximum</c> is that value and both its parts fit a signed 64-bit integer.</param>
    /// <exception cref="BudgetExceededException">A charge took CPU or memory below zero.</exception>
    /// <returns>The resulting term and consumed execution units.</returns>
    public static (Term<DeBruijn> Result, ExUnitsResult ExUnits) EvaluateTerm(
        Term<DeBruijn> term,
        ExBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(term);

        CekMachine machine = new(budget);
        Term<DeBruijn> result = machine.Run(term);

        return (result, UsedUnits(budget ?? ExBudget.Unlimited, machine.RemainingBudget));
    }
}
