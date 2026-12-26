using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Wallet;
using Chrysalis.Wallet.Models.Keys;
using Chrysalis.Wallet.Utils;

namespace Chrysalis.Tx.Extensions;

/// <summary>
/// Extension methods for signing Cardano transactions.
/// </summary>
public static class TransactionExtensions
{
    /// <summary>
    /// Signs a transaction with the given private key.
    /// A witness whose key is already present takes the place of the first such witness and later ones of that key are removed, so signing again with the same key gives identical bytes and the other witnesses keep their order.
    /// </summary>
    public static Transaction Sign(this Transaction self, PrivateKey privateKey)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        return self.AddWitnesses([MakeWitness(BodyHash(self), privateKey)]);
    }

    /// <summary>
    /// Signs a transaction with multiple private keys in a single call.
    /// Hashes the transaction body once and accumulates all witnesses.
    /// A witness whose key is already present takes the place of the first such witness and later ones of that key are removed, so signing again with the same key gives identical bytes and the other witnesses keep their order.
    /// </summary>
    public static Transaction Sign(this Transaction self, params PrivateKey[] keys)
    {
        if (self is null) { throw CborUnionWire.Uninitialized(nameof(Transaction)); }
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Length == 0)
        {
            return self;
        }

        byte[] bodyHash = BodyHash(self);
        return self.AddWitnesses(keys.Select(key => MakeWitness(bodyHash, key)));
    }

    /// <summary>
    /// Signs a transaction with a wallet's keys: always the payment key, and the stake key too when the body requires it through a certificate, a withdrawal from <see cref="HdWallet.StakeAddress"/> or the required signers (in a Dijkstra body, the guards that are keys).
    /// Votes never ask for the stake key, since it is not a voter credential. The witnesses are added as <see cref="Sign(Transaction, PrivateKey[])"/> adds them.
    /// A wallet whose stake key alone the body requires, as when it only withdraws or delegates while another wallet pays, signs with <see cref="Sign(Transaction, PrivateKey)"/> and its <see cref="HdWallet.StakeKey"/> instead: a builder prices the fee for the keys the body requires, and the payment witness this method adds would leave it short.
    /// </summary>
    public static Transaction Sign(this Transaction self, HdWallet wallet)
    {
        ArgumentNullException.ThrowIfNull(wallet);

        TransactionBody body = SignableBody(self);
        (WitnessRequirements requirements, _) = WitnessRequirements.Collect([], [], [], body.Withdrawals, body.Certificates ?? [], [], RequiredKeys(body), null, [], [], []);
        KeyHash stakeKeyHash = new(HashUtil.Blake2b224(wallet.StakeKey.GetPublicKey().Key.Span));
        PrivateKey[] keys = requirements.VKeyHashes.Contains(stakeKeyHash) ? [wallet.PaymentKey, wallet.StakeKey] : [wallet.PaymentKey];
        return self.Sign(keys);
    }

    /// <summary>
    /// Creates the witness the given private key gives the transaction's body, without adding it: hashes the body (Blake2b-256) on every call.
    /// </summary>
    public static VKeyWitness CreateWitness(this Transaction self, PrivateKey privateKey)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        return MakeWitness(BodyHash(self), privateKey);
    }

    /// <summary>
    /// Adds the given VKey witnesses to a transaction; signs nothing.
    /// A witness whose key is already present takes the place of the first such witness and later ones of that key are removed, so signing again with the same key gives identical bytes and the other witnesses keep their order.
    /// </summary>
    public static Transaction AddWitnesses(this Transaction self, IEnumerable<VKeyWitness> witnesses)
    {
        ArgumentNullException.ThrowIfNull(witnesses);

        _ = SignableBody(self);
        List<VKeyWitness> vkeyWitnessSet = self.Witnesses.VKeyWitnesses is { } existing ?
            [.. existing] : [];
        foreach (VKeyWitness witness in witnesses)
        {
            AddOrReplace(vkeyWitnessSet, witness);
        }

        // From protocol version 9 a node cannot decode an empty key witness list: with no witness at all the transaction stays as it is.
        return vkeyWitnessSet.Count == 0 ? self : RebuildWithWitnesses(self, vkeyWitnessSet);
    }

    /// <summary>
    /// Gets each output of the transaction as the UTxO it creates, the transaction id with the output's index.
    /// Hashes the body (Blake2b-256) once.
    /// </summary>
    public static IReadOnlyList<ResolvedInput> GetOutputUtxos(this Transaction self)
    {
        TransactionBody body = self.Body;
        TxId id = body.Hash;
        List<ResolvedInput> utxos = [];
        foreach (TransactionOutput output in body.Outputs)
        {
            utxos.Add(new ResolvedInput(TransactionInput.Create(id, (ulong)utxos.Count), output));
        }
        return utxos;
    }

    /// <summary>
    /// Returns the key hashes the transaction needs and does not yet carry as vkey witnesses: the payment keys of its spent and collateral inputs, its withdrawal, certificate and vote credentials, its required signers (in a Dijkstra body, the guards that are keys),
    /// and the keys under each native script it runs that its present witnesses do not already satisfy (time locks and guard conditions count as satisfied; under an unsatisfied any or n-of-k branch every unsigned key is listed). In a Conway-form transaction that a node reads at protocol version 12 the reference scripts of its own outputs also count as provided; those are not walked, as the transaction does not tell its version.
    /// <paramref name="utxos"/> must hold the resolved output of every input, collateral input and reference input of the transaction; the first one missing throws <see cref="ArgumentException"/> naming its id and index.
    /// A Byron input throws <see cref="ArgumentException"/>, because its bootstrap witness has no key hash; a Dijkstra transaction with sub-transactions or a script guard throws <see cref="InvalidOperationException"/>, because the walk covers neither;
    /// a genesis key delegation or move-instantaneous-rewards certificate throws <see cref="NotSupportedException"/>, because Conway gives it no witness rule; a native script it runs with a part inside more than 64 lists throws <see cref="NotSupportedException"/> too; an empty result means every required key has signed.
    /// </summary>
    public static IReadOnlyList<KeyHash> MissingSigners(this Transaction self, IReadOnlyCollection<ResolvedInput> utxos)
    {
        ArgumentNullException.ThrowIfNull(utxos);

        TransactionBody body = self.Body;
        if (body is DijkstraTransactionBody dijkstra && (dijkstra.SubTransactions is { } || (dijkstra.Guards ?? []).Any(guard => guard is Credential { Type: not 0 })))
        {
            throw new InvalidOperationException("The keys of sub-transactions and of script guards are not walked.");
        }
        TransactionWitnessSet witnesses = self.Witnesses;
        foreach (TransactionInput input in body.Inputs.Concat(body.Collateral ?? []).Concat(body.ReferenceInputs ?? []))
        {
            if (!utxos.Any(utxo => TxBuilder.InputComparer.Compare(utxo.Outref, input) == 0))
            {
                throw new ArgumentException($"No resolved output for input {input.TransactionId}#{input.Index}.", nameof(utxos));
            }
        }

        (WitnessRequirements requirements, List<NativeScript> required) = WitnessRequirements.Collect(body.Inputs, body.Collateral ?? [], body.ReferenceInputs ?? [], body.Withdrawals,
            body.Certificates ?? [], body.GetVotingProcedures()?.Keys ?? [], RequiredKeys(body), body.Mint, body.ProposalProcedures ?? [], [.. witnesses.NativeScripts ?? [], .. OutputScripts(body)], utxos);
        if (requirements.BootstrapAttributes.Count > 0)
        {
            throw new ArgumentException("An input at a Byron address has a bootstrap witness, which has no key hash.", nameof(self));
        }

        HashSet<KeyHash> signed = [];
        foreach (VKeyWitness witness in witnesses.VKeyWitnesses ?? [])
        {
            _ = signed.Add(new KeyHash(HashUtil.Blake2b224(witness.VKey.Span)));
        }

        List<KeyHash> missing = [.. requirements.VKeyHashes.Where(key => !signed.Contains(key))];
        foreach (NativeScript script in required.Where(candidate => !Satisfied(candidate, signed)))
        {
            AddUnsigned(script, signed, missing);
        }
        return missing;
    }

    // The body of a transaction the library signs: from Alonzo on.
    private static TransactionBody SignableBody(Transaction self) => self switch
    {
        PostMaryTransaction or DijkstraTransaction or DijkstraLegacyTransaction => self.Body,
        AllegraTransaction or ShelleyTransaction => throw Unsupported(self.Value),
        null => throw CborUnionWire.Uninitialized(nameof(Transaction))
    };

    // The keys the body names to sign: the required signers, which from Dijkstra on are the guards that are keys (cardano-ledger 48bf9494a9, Dijkstra/TxBody.hs:1423-1427).
    private static IEnumerable<KeyHash> RequiredKeys(TransactionBody body) => body is not DijkstraTransactionBody dijkstra ? body.RequiredSigners ?? []
        : (dijkstra.Guards ?? []).SelectMany<Guard, KeyHash>(guard => guard switch
        {
            GuardKeyHash key => [new KeyHash(key.Hash.Span)],
            Credential { Type: 0 } credential => [new KeyHash(credential.Hash.AsSpan())],
            _ => []
        });

    // The native scripts that the outputs and the collateral return of a Dijkstra body hold as reference scripts: from protocol version 12, which that form needs, they count as provided (TransactionValidator.ScriptAlsoInOutput).
    private static IEnumerable<NativeScript> OutputScripts(TransactionBody body) => body is not DijkstraTransactionBody dijkstra ? []
        : (dijkstra.CollateralReturn is { } returned ? dijkstra.Outputs.Append(returned) : dijkstra.Outputs).SelectMany<TransactionOutput, NativeScript>(output =>
            output is PostAlonzoTransactionOutput { ScriptRef: { } reference } && reference.Deserialize<Script>() is MultiSigScript native ? [native.NativeScript] : []);

    private static byte[] BodyHash(Transaction self) => HashUtil.Blake2b256(CborSerializer.Serialize(SignableBody(self)));

    private static VKeyWitness MakeWitness(byte[] bodyHash, PrivateKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return VKeyWitness.Create(key.GetPublicKey().Key, key.Sign(bodyHash));
    }

    private static bool Satisfied(NativeScript script, HashSet<KeyHash> signed) => script switch
    {
        ScriptPubKey key => signed.Contains(key.KeyHash),
        ScriptAll => script.Scripts.All(child => Satisfied(child, signed)),
        ScriptAny => script.Scripts.Any(child => Satisfied(child, signed)),
        ScriptNOfK nOfK => script.Scripts.Count(child => Satisfied(child, signed)) >= nOfK.N,
        _ => true
    };

    // Under an any or n-of-k script every unsigned key is listed; under an all script only the children it still lacks.
    private static void AddUnsigned(NativeScript script, HashSet<KeyHash> signed, List<KeyHash> missing)
    {
        if (script is ScriptPubKey key)
        {
            if (!signed.Contains(key.KeyHash) && !missing.Contains(key.KeyHash))
            {
                missing.Add(key.KeyHash);
            }
            return;
        }
        foreach (NativeScript child in script.Scripts)
        {
            if (script is not ScriptAll || !Satisfied(child, signed))
            {
                AddUnsigned(child, signed, missing);
            }
        }
    }

    // The text names the case type, so a caller sees which era it handed in (a union's Value is the case it holds).
    private static InvalidOperationException Unsupported(object? value) => new($"Transaction type not supported: {value?.GetType().Name}");

    // The witness takes the place of the first witness with its key, and later ones with that key are removed; a new key is appended.
    private static void AddOrReplace(List<VKeyWitness> witnesses, VKeyWitness witness)
    {
        bool SameKey(VKeyWitness existing) => existing.VKey.Span.SequenceEqual(witness.VKey.Span);
        int first = witnesses.FindIndex(SameKey);
        _ = witnesses.RemoveAll(SameKey);
        witnesses.Insert(first < 0 ? witnesses.Count : first, witness);
    }

    private static Transaction RebuildWithWitnesses(Transaction tx, List<VKeyWitness> vKeyWitnesses)
    {
        // The Dijkstra set has the keys of the earlier sets, 0 to 7, and 8: it reads them all, and 8 is written only in a Dijkstra form.
        DijkstraTransactionWitnessSet existingWitnesses = DijkstraTransactionWitnessSet.Read(tx.Witnesses.Raw);
        DijkstraTransactionWitnessSet newWitnessSet = DijkstraTransactionWitnessSet.Create(
            vKeyWitnesses: CborList.Create(vKeyWitnesses, hasSetTag: true),
            nativeScripts: existingWitnesses.NativeScripts,
            bootstrapWitnesses: existingWitnesses.BootstrapWitnesses,
            plutusV1Scripts: existingWitnesses.PlutusV1Scripts,
            plutusDataSet: existingWitnesses.PlutusDataSet,
            redeemers: existingWitnesses.Redeemers,
            plutusV2Scripts: existingWitnesses.PlutusV2Scripts,
            plutusV3Scripts: existingWitnesses.PlutusV3Scripts,
            plutusV4Scripts: tx is PostMaryTransaction ? null : existingWitnesses.PlutusV4Scripts
        );

        return tx switch
        {
            DijkstraTransaction dijkstra => DijkstraTransaction.Create(dijkstra.Body, newWitnessSet, dijkstra.AuxiliaryData),
            DijkstraLegacyTransaction legacy => DijkstraLegacyTransaction.Create(legacy.Body, newWitnessSet, legacy.IsValid, legacy.AuxiliaryData),
            PostMaryTransaction modern => PostMaryTransaction.Create(modern.Body, PostAlonzoTransactionWitnessSet.Read(newWitnessSet.Raw), modern.IsValid, modern.AuxiliaryData),
            AllegraTransaction or ShelleyTransaction => throw Unsupported(tx.Value),
            null => throw CborUnionWire.Uninitialized(nameof(Transaction))
        };
    }
}
