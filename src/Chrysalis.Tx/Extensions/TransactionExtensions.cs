using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Wallet.Models.Keys;
using Chrysalis.Wallet.Utils;

namespace Chrysalis.Tx.Extensions;

/// <summary>
/// Extension methods for signing Cardano transactions.
/// </summary>
public static class TransactionExtension
{
    /// <summary>
    /// Signs a transaction with the given private key.
    /// </summary>
    public static Transaction Sign(this Transaction self, PrivateKey privateKey)
    {
        ArgumentNullException.ThrowIfNull(privateKey);

        PostMaryTransaction tx = self switch
        {
            PostMaryTransaction postMaryTransaction => postMaryTransaction,
            AllegraTransaction or ShelleyTransaction or DijkstraTransaction or DijkstraLegacyTransaction => throw new InvalidOperationException("Transaction type not supported"),
            null => throw CborUnionWire.Uninitialized(nameof(Transaction))
        };
        byte[] txBodyBytes = CborSerializer.Serialize(tx.Body);
        byte[] signature = privateKey.Sign(HashUtil.Blake2b256(txBodyBytes));
        VKeyWitness vkeyWitness = VKeyWitness.Create(privateKey.GetPublicKey().Key, signature);
        List<VKeyWitness> vKeyWitnesses = tx.Witnesses.VKeyWitnessSet is { } existing ?
            [.. existing] : [];

        vKeyWitnesses.Add(vkeyWitness);

        return RebuildWithWitnesses(tx, vKeyWitnesses);
    }

    /// <summary>
    /// Signs a transaction with multiple private keys in a single call.
    /// Hashes the transaction body once and accumulates all witnesses.
    /// </summary>
    public static Transaction Sign(this Transaction self, params PrivateKey[] keys)
    {
        if (self is null) { throw CborUnionWire.Uninitialized(nameof(Transaction)); }
        ArgumentNullException.ThrowIfNull(keys);

        if (keys.Length == 0)
        {
            return self;
        }

        if (keys.Length == 1)
        {
            return self.Sign(keys[0]);
        }

        PostMaryTransaction tx = self switch
        {
            PostMaryTransaction postMaryTransaction => postMaryTransaction,
            AllegraTransaction or ShelleyTransaction or DijkstraTransaction or DijkstraLegacyTransaction => throw new InvalidOperationException("Transaction type not supported"),
            null => throw CborUnionWire.Uninitialized(nameof(Transaction))
        };

        byte[] txHash = HashUtil.Blake2b256(CborSerializer.Serialize(tx.Body));
        List<VKeyWitness> vKeyWitnesses = tx.Witnesses.VKeyWitnessSet is { } existing
            ? [.. existing]
            : [];

        foreach (PrivateKey key in keys)
        {
            byte[] signature = key.Sign(txHash);
            vKeyWitnesses.Add(VKeyWitness.Create(key.GetPublicKey().Key, signature));
        }

        return RebuildWithWitnesses(tx, vKeyWitnesses);
    }

    /// <summary>
    /// Signs a transaction with the given list of VKey witnesses.
    /// </summary>
    public static Transaction Sign(this Transaction self, List<VKeyWitness> vKeyWitnesses)
    {
        ArgumentNullException.ThrowIfNull(vKeyWitnesses);

        PostMaryTransaction tx = self switch
        {
            PostMaryTransaction postMaryTransaction => postMaryTransaction,
            AllegraTransaction or ShelleyTransaction or DijkstraTransaction or DijkstraLegacyTransaction => throw new InvalidOperationException("Transaction type not supported"),
            null => throw CborUnionWire.Uninitialized(nameof(Transaction))
        };
        List<VKeyWitness> vkeyWitnessSet = tx.Witnesses.VKeyWitnessSet is { } existing ?
            [.. existing] : [];
        vkeyWitnessSet.AddRange(vKeyWitnesses);

        return RebuildWithWitnesses(tx, vkeyWitnessSet);
    }

    private static PostMaryTransaction RebuildWithWitnesses(PostMaryTransaction tx, List<VKeyWitness> vKeyWitnesses)
    {
        PostAlonzoTransactionWitnessSet existingWitnesses = tx.Witnesses switch
        {
            PostAlonzoTransactionWitnessSet ws => ws,
            AlonzoTransactionWitnessSet ws => PostAlonzoTransactionWitnessSet.Create(
                nativeScripts: ws.NativeScripts, bootstrapWitnesses: ws.BootstrapWitnesses,
                plutusV1Scripts: ws.PlutusV1Scripts, plutusDataSet: ws.PlutusDataSet, redeemers: ws.Redeemers),
            DijkstraTransactionWitnessSet => throw new InvalidOperationException("Transaction type not supported"),
            null => throw CborUnionWire.Uninitialized(nameof(TransactionWitnessSet))
        };

        PostAlonzoTransactionWitnessSet newWitnessSet = PostAlonzoTransactionWitnessSet.Create(
            vKeyWitnesses: CborList.Create(vKeyWitnesses, hasSetTag: true),
            nativeScripts: existingWitnesses.NativeScripts,
            bootstrapWitnesses: existingWitnesses.BootstrapWitnesses,
            plutusV1Scripts: existingWitnesses.PlutusV1Scripts,
            plutusDataSet: existingWitnesses.PlutusDataSet,
            redeemers: existingWitnesses.Redeemers,
            plutusV2Scripts: existingWitnesses.PlutusV2Scripts,
            plutusV3Scripts: existingWitnesses.PlutusV3Scripts
        );

        return PostMaryTransaction.Create(tx.Body, newWitnessSet, tx.IsValid, tx.AuxiliaryData);
    }
}
