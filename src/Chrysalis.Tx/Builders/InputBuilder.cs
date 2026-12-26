using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Extensions;

namespace Chrysalis.Tx.Builders;

/// <summary>
/// Result of building an input with its witness requirements.
/// </summary>
public sealed record InputBuilderResult(
    TransactionInput Input,
    TransactionOutput Utxo,
    WitnessRequirements Requirements);

/// <summary>
/// Builds a transaction input with type-safe witness requirement tracking.
/// Follows CML's SingleInputBuilder pattern — each input declares upfront
/// what witnesses it needs (payment key, native script, or Plutus script).
/// </summary>
public sealed class InputBuilder(TransactionInput input, TransactionOutput utxo)
{
    private readonly TransactionInput _input = input;
    private readonly TransactionOutput _utxo = utxo;

    /// <summary>
    /// Standard payment key input — no scripts, just a signature.
    /// </summary>
    public InputBuilderResult PaymentKey() =>
        new(_input, _utxo, new WitnessRequirements());

    /// <summary>
    /// Native script input — the script is supplied through AddNativeScript (witness set) or a reference input whose output carries it.
    /// </summary>
    public InputBuilderResult NativeScript(NativeScript script)
    {
        WitnessRequirements reqs = new();
        _ = reqs.ScriptHashes.Add(script.Hash());
        return new(_input, _utxo, reqs);
    }

    /// <summary>
    /// Plutus script input with an explicit datum (for UTxOs locked with a datum hash).
    /// </summary>
    /// <exception cref="ArgumentException">A datum is given for a UTxO that holds an inline datum: the ledger refuses a datum in the witness set that nothing asks for.</exception>
    public InputBuilderResult PlutusScript(
        Script script,
        PlutusData redeemer,
        PlutusData datum,
        params KeyHash[] requiredSigners)
    {
        RefuseDatumBesideInlineDatum(datum);
        WitnessRequirements reqs = new() { RedeemerData = redeemer };
        _ = reqs.ScriptHashes.Add(script.Hash());
        reqs.ScriptWitnesses.Add(script);
        reqs.Datums.Add(datum);
        AddSigners(reqs, requiredSigners);
        return new(_input, _utxo, reqs);
    }

    /// <summary>
    /// Plutus script input with an explicit datum, taking the redeemer as any typed value.
    /// </summary>
    /// <exception cref="ArgumentException">A datum is given for a UTxO that holds an inline datum: the ledger refuses a datum in the witness set that nothing asks for.</exception>
    public InputBuilderResult PlutusScript(
        Script script,
        ICborType redeemer,
        PlutusData datum,
        params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        return PlutusScript(script, TxBuilder.ToPlutusData(redeemer), datum, requiredSigners);
    }

    /// <summary>
    /// Plutus script input with an inline datum (datum is in the UTxO, not in the witness set).
    /// </summary>
    public InputBuilderResult PlutusScriptInlineDatum(
        Script script,
        PlutusData redeemer,
        params KeyHash[] requiredSigners)
    {
        WitnessRequirements reqs = new() { RedeemerData = redeemer };
        _ = reqs.ScriptHashes.Add(script.Hash());
        reqs.ScriptWitnesses.Add(script);
        AddSigners(reqs, requiredSigners);
        return new(_input, _utxo, reqs);
    }

    /// <summary>
    /// Plutus script input with an inline datum, taking the redeemer as any typed value.
    /// </summary>
    public InputBuilderResult PlutusScriptInlineDatum(
        Script script,
        ICborType redeemer,
        params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        return PlutusScriptInlineDatum(script, TxBuilder.ToPlutusData(redeemer), requiredSigners);
    }

    /// <summary>
    /// Plutus script input using a reference script (script is in a reference input, not the witness set).
    /// </summary>
    /// <exception cref="ArgumentException">A datum is given for a UTxO that holds an inline datum: the ledger refuses a datum in the witness set that nothing asks for.</exception>
    public InputBuilderResult PlutusScriptRef(
        ScriptHash scriptHash,
        PlutusData redeemer,
        PlutusData? datum = null,
        params KeyHash[] requiredSigners)
    {
        RefuseDatumBesideInlineDatum(datum);
        WitnessRequirements reqs = new() { RedeemerData = redeemer };
        _ = reqs.ScriptRefHashes.Add(scriptHash);
        if (datum is { } present)
        {
            reqs.Datums.Add(present);
        }

        AddSigners(reqs, requiredSigners);
        return new(_input, _utxo, reqs);
    }

    /// <summary>
    /// Plutus script input using a reference script, taking the redeemer as any typed value.
    /// </summary>
    /// <exception cref="ArgumentException">A datum is given for a UTxO that holds an inline datum: the ledger refuses a datum in the witness set that nothing asks for.</exception>
    public InputBuilderResult PlutusScriptRef(
        ScriptHash scriptHash,
        ICborType redeemer,
        PlutusData? datum = null,
        params KeyHash[] requiredSigners)
    {
        ArgumentNullException.ThrowIfNull(redeemer);
        return PlutusScriptRef(scriptHash, TxBuilder.ToPlutusData(redeemer), datum, requiredSigners);
    }

    private static void AddSigners(WitnessRequirements reqs, KeyHash[] signers)
    {
        ArgumentNullException.ThrowIfNull(signers);
        foreach (KeyHash signer in signers)
        {
            reqs.RequiredSigners.Add(signer);
        }
    }

    private void RefuseDatumBesideInlineDatum(PlutusData? datum)
    {
        if (datum is not null && _utxo is PostAlonzoTransactionOutput { Datum: InlineDatumOption })
        {
            throw new ArgumentException("The UTxO holds an inline datum, which the script reads from it: a datum given beside it would stand in the witness set, where the ledger refuses a datum that nothing asks for. Spend it with PlutusScriptInlineDatum, or PlutusScriptRef without a datum, and where an output names that datum by its hash, add it with TransactionBuilder.AddPlutusData(datum).", nameof(datum));
        }
    }
}
