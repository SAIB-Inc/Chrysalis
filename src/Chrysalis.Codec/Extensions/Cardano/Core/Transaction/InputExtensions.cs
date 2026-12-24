using CBlock = Chrysalis.Codec.Types.Cardano.Core.Block;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Redeemer = Chrysalis.Codec.Types.Cardano.Core.TransactionWitness.RedeemerEntry;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec;

/// <summary>
/// Extension methods for <see cref="TransactionInput"/> to resolve redeemers.
/// </summary>
public static class InputExtensions
{
    /// <summary>
    /// Resolves the redeemer for this input within the given block.
    /// </summary>
    /// <param name="self">The transaction input instance.</param>
    /// <param name="block">The block containing the transaction.</param>
    /// <returns>The Spend redeemer entry of this input, or null if no transaction of the block spends it or it has no Spend redeemer.</returns>
    public static Redeemer? Redeemer(
        this TransactionInput self,
        CBlock block
    )
    {
        // A body the block lists as invalid failed its scripts: it spent its collateral, not its inputs, so it is passed over.
        CborList<int> invalid = block.InvalidTransactions() ?? [];
        // foreach, not LINQ: a LINQ call over a list struct boxes it (24 B a call).
        // The body that spends the input, and the input's position in it: the number of its distinct inputs the ledger orders before this one.
        int txBodyIndex = -1;
        ulong inputIndex = 0;
        int bodyIndex = 0;
        foreach (TransactionBody body in block.TransactionBodies)
        {
            bool spends = false;
            foreach (TransactionInput input in body.Inputs)
            {
                spends |= TransactionInputComparer.Instance.Compare(input, self) == 0;
            }

            foreach (int failed in invalid)
            {
                spends &= failed != bodyIndex;
            }

            if (spends)
            {
                txBodyIndex = bodyIndex;
                int place = 0;
                foreach (TransactionInput input in body.Inputs)
                {
                    inputIndex += TransactionInputComparer.Instance.Compare(input, self) < 0 && FirstPlace(body, input) == place ? 1UL : 0UL;
                    place++;
                }

                break;
            }

            bodyIndex++;
        }

        if (txBodyIndex < 0)
        {
            return null;
        }

        TransactionWitnessSet witnessSet = default;
        int setIndex = 0;
        foreach (TransactionWitnessSet candidate in block.TransactionWitnessSets)
        {
            if (setIndex++ == txBodyIndex)
            {
                witnessSet = candidate;
                break;
            }
        }

        // A missing set is the no-case union (the default value).
        if (witnessSet is null)
        {
            return null;
        }

        // The ledger reads the list form into a map, so of two list entries for one input the last counts.
        return witnessSet.Redeemers switch
        {
            RedeemerList list => list.Value
                .Where(re => re.Tag == SpendTag && re.Index == inputIndex)
                .Select(re => (Redeemer?)re)
                .LastOrDefault(),
            RedeemerMap map => map.Value
                .Where(dict => dict.Key.Tag == SpendTag && dict.Key.Index == inputIndex)
                .Select(e => (Redeemer?)CombineRedeemerEntry(e.Key, e.Value))
                .FirstOrDefault(),
            _ => null
        };
    }

    // redeemer_tag 0 of the ledger: the purpose of a redeemer for a spent input.
    private const int SpendTag = 0;

    // The ledger reads a body's inputs as a set, so an input a body lists twice (one before Conway may) counts once, at its first place.
    private static int FirstPlace(TransactionBody body, TransactionInput input)
    {
        int place = 0;
        foreach (TransactionInput candidate in body.Inputs)
        {
            if (TransactionInputComparer.Instance.Compare(candidate, input) == 0)
            {
                break;
            }

            place++;
        }

        return place;
    }

    internal static Redeemer CombineRedeemerEntry(RedeemerKey key, RedeemerValue value)
    {
        ReadOnlySpan<byte> keyContent = ArrayContent(key.Raw.Span);
        ReadOnlySpan<byte> valueContent = ArrayContent(value.Raw.Span);

        byte[] result = new byte[1 + keyContent.Length + valueContent.Length];
        result[0] = 0x84;
        keyContent.CopyTo(result.AsSpan(1));
        valueContent.CopyTo(result.AsSpan(1 + keyContent.Length));
        return RedeemerEntry.Read(result);
    }

    private static ReadOnlySpan<byte> ArrayContent(ReadOnlySpan<byte> encoded)
    {
        CborReader reader = new(encoded);
        reader.ReadBeginArray();
        // Raw is one complete array; the last byte is the outer break only for the indefinite form.
        return reader.ReadSize() < 0 ? reader.Buffer[..^1] : reader.Buffer;
    }
}
