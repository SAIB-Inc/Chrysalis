using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using SAIB.Cbor.Serialization;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;

namespace Chrysalis.Tx.Builders;

/// <summary>
/// Tracks witness requirements accumulated during transaction building.
/// Each input, mint, withdrawal, or certificate declares what witnesses it needs.
/// </summary>
public sealed class WitnessRequirements
{
    /// <summary>Verification key hashes that must sign the transaction.</summary>
    public HashSet<KeyHash> VKeyHashes { get; } = [];

    /// <summary>Script hashes that must be provided in the witness set.</summary>
    public HashSet<ScriptHash> ScriptHashes { get; } = [];

    /// <summary>Script hashes satisfied by reference inputs (excluded from witness set).</summary>
    public HashSet<ScriptHash> ScriptRefHashes { get; } = [];

    /// <summary>Scripts to include in the witness set.</summary>
    public List<Script> ScriptWitnesses { get; } = [];

    /// <summary>Plutus datums to include in the witness set.</summary>
    public List<PlutusData> Datums { get; } = [];

    /// <summary>Required signer key hashes (for Plutus scripts that check signatories).</summary>
    public List<KeyHash> RequiredSigners { get; } = [];

    private const int MaxScriptLists = 64;

    private PlutusData _redeemerData;

    /// <summary>Redeemer data associated with this input/action.</summary>
    public PlutusData? RedeemerData
    {
        get => _redeemerData is null ? null : _redeemerData;
        set => _redeemerData = value is { } data
            ? data is null ? throw CborUnionWire.Uninitialized(nameof(PlutusData)) : data
            : default;
    }

    internal List<ReadOnlyMemory<byte>> BootstrapAttributes { get; } = [];

    internal static WitnessRequirements FromBuilder(TransactionBuilder builder, IReadOnlyCollection<ResolvedInput> utxos)
    {
        (WitnessRequirements result, List<NativeScript> required) = Collect(builder.Inputs, builder.CollateralInputs ?? [], builder.ReferenceInputs ?? [], builder.CurrentWithdrawals?.Value,
            builder.CertificatesList ?? [], builder.Votes?.Value.Keys.AsEnumerable() ?? [], builder.RequiredSigners ?? [], builder.Mint?.Value,
            builder.ProposalProcedures ?? CborList.Create<ProposalProcedure>([]), builder.NativeScripts ?? [],
            builder.Era is Era.Dijkstra ? OwnOutputs(builder.Outputs, builder.CollateralReturn) : [], utxos);
        foreach (NativeScript script in required)
        {
            AddNativeKeys(script, result.VKeyHashes);
        }
        return result;
    }

    // The outputs whose reference scripts a transaction in the Dijkstra form provides to itself, the collateral return included: from protocol version 12, which that form needs, they count (TransactionValidator.ScriptAlsoInOutput).
    internal static IEnumerable<TransactionOutput> OwnOutputs(IEnumerable<TransactionOutput> outputs, TransactionOutput? collateralReturn) =>
        collateralReturn is { } returned ? outputs.Append(returned) : outputs;

    // The walk of the credentials a transaction's parts require, for a builder and for a built transaction; it returns the native scripts it found required and adds none of their keys, as which of them a caller needs differs.
    internal static (WitnessRequirements Requirements, List<NativeScript> Required) Collect(
        IEnumerable<TransactionInput> inputs, IEnumerable<TransactionInput> collateral, IEnumerable<TransactionInput> referenceInputs, CborMap<RewardAccount, ulong>? withdrawals,
        IEnumerable<Certificate> certificates, IEnumerable<Voter> voters, IEnumerable<KeyHash> requiredSigners, CborMap<PolicyId, TokenBundleMint>? mint,
        IEnumerable<ProposalProcedure> proposals, IEnumerable<NativeScript> witnessScripts, IEnumerable<TransactionOutput> ownOutputs, IReadOnlyCollection<ResolvedInput> utxos)
    {
        WitnessRequirements result = new();
        HashSet<string> byronRoots = [];
        List<NativeScript> nativeScripts = [.. witnessScripts];
        foreach (TransactionInput input in inputs)
        {
            ResolvedInput resolved = TransactionBuilderExtensions.Resolve(input, utxos);
            AddPayment(resolved);
            AddScriptRef(resolved.Output);
        }
        foreach (TransactionInput input in collateral)
        {
            AddPayment(TransactionBuilderExtensions.Resolve(input, utxos));
        }
        foreach (TransactionInput input in referenceInputs)
        {
            AddScriptRef(TransactionBuilderExtensions.Resolve(input, utxos).Output);
        }
        foreach (TransactionOutput output in ownOutputs)
        {
            AddScriptRef(output);
        }
        if (withdrawals is { } accounts)
        {
            foreach ((RewardAccount account, _) in accounts)
            {
                AddCredential((account.Value.Span[0] & 0x10) != 0, account.Value.Span.Slice(1, 28));
            }
        }
        foreach (Certificate certificate in certificates)
        {
            if (CertificateCredential.Pool(certificate) is { } registered)
            {
                AddCredential(false, registered.Operator.AsSpan());
                foreach (KeyHash owner in registered.Owners)
                {
                    AddCredential(false, owner.AsSpan());
                }
            }
            else if (certificate is PoolRetirement retirement)
            {
                AddCredential(false, retirement.PoolKeyHash.AsSpan());
            }
            else if (CertificateCredential.WitnessCredential(certificate) is { } credential)
            {
                AddCredential(credential.Type == 1, credential.Hash.AsSpan());
            }
        }
        foreach (Voter voter in voters)
        {
            AddCredential(voter.Tag is 1 or 3, voter.Hash.AsSpan());
        }
        foreach (KeyHash key in requiredSigners)
        {
            AddCredential(false, key.AsSpan());
        }
        if (mint is { } minted)
        {
            foreach ((PolicyId policy, _) in minted)
            {
                AddCredential(true, policy.AsSpan());
            }
        }
        foreach (ProposalProcedure proposal in proposals)
        {
            ScriptHash? policy = proposal.GovAction.PolicyHash;
            if (policy is { } hash)
            {
                AddCredential(true, hash.AsSpan());
            }
        }
        return (result, [.. nativeScripts.Where(script => result.ScriptHashes.Contains(script.Hash())).DistinctBy(script => script.Hash()).Select(Bounded)]);

        void AddCredential(bool script, ReadOnlySpan<byte> hash) => _ = script ? result.ScriptHashes.Add(new ScriptHash(hash)) : result.VKeyHashes.Add(new KeyHash(hash));
        void AddPayment(ResolvedInput resolved)
        {
            ReadOnlyMemory<byte> address = resolved.Output.Address;
            int type = address.Span[0] >> 4;
            if (type == 8)
            {
                CborReader reader = new(ByronAddress.Read(address).Payload.Value.Span);
                reader.ReadBeginArray();
                _ = reader.ReadSize();
                string root = Convert.ToHexStringLower(reader.ReadByteString());
                ReadOnlySpan<byte> attributes = reader.Buffer;
                reader.SkipDataItem();
                if (byronRoots.Add(root))
                {
                    result.BootstrapAttributes.Add(attributes[..(attributes.Length - reader.Buffer.Length)].ToArray());
                }
            }
            else
            {
                AddCredential((type & 1) != 0, address.Span.Slice(1, 28));
            }
        }
        void AddScriptRef(TransactionOutput output)
        {
            if (output is not PostAlonzoTransactionOutput { ScriptRef: { } script })
            {
                return;
            }
            CborReader reader = new(script.Value.Span);
            reader.ReadBeginArray();
            _ = reader.ReadSize();
            if (reader.ReadUInt64() == 0 && script.Deserialize<Script>() is MultiSigScript native)
            {
                nativeScripts.Add(native.NativeScript);
            }
        }
    }

    // The walks over a required script call themselves once for each list, and the ledger limits a script by the size of its transaction, not by its nesting: without a limit a stranger's script could end the process.
    private static NativeScript Bounded(NativeScript script) => NestsDeeper(script, MaxScriptLists)
        ? throw new NotSupportedException($"Native script {script.Hash()} holds more than {MaxScriptLists} lists inside each other.") : script;

    // Whether a part of the script stands inside more than the given number of lists; it looks no deeper than that.
    private static bool NestsDeeper(NativeScript script, int lists) => script.Scripts.Any(child => lists == 0 || NestsDeeper(child, lists - 1));

    private static void AddNativeKeys(NativeScript script, HashSet<KeyHash> keys)
    {
        if (script is ScriptPubKey key)
        {
            _ = keys.Add(key.KeyHash);
            return;
        }
        foreach (NativeScript child in script.Scripts)
        {
            AddNativeKeys(child, keys);
        }
    }
}
