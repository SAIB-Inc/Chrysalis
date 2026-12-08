using CBlock = Chrysalis.Codec.Types.Cardano.Core.Block;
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
    /// <returns>The redeemer entry, or null if not found.</returns>
    public static Redeemer? Redeemer(
        this TransactionInput self,
        CBlock block
    )
    {
        // foreach, not LINQ: a LINQ call over a list struct boxes it (24 B a call).
        TransactionBody target = default;
        int txBodyIndex = 0;
        int bodyIndex = 0;
        foreach (TransactionBody body in block.TransactionBodies)
        {
            if (bodyIndex == 0)
            {
                target = body;
            }

            if (Spends(body, self))
            {
                target = body;
                txBodyIndex = bodyIndex;
                break;
            }

            bodyIndex++;
        }

        // The first body answers when none spends the input; with no body the index stays 0.
        ulong inputIndex = 0;
        if (target is not null)
        {
            ulong position = 0;
            foreach (TransactionInput input in TransactionInputList.Lazy(target)
                .OrderBy(e => string.Concat(Convert.ToHexString(e.TransactionId.AsSpan()), e.Index)))
            {
                if (input.TransactionId == self.TransactionId)
                {
                    inputIndex = position;
                    break;
                }

                position++;
            }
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

        // A missing set is the no-case union (the default value), as FirstOrDefault gave.
        if (witnessSet is null)
        {
            return null;
        }

        return witnessSet.Redeemers switch
        {
            RedeemerList list => list.Value
                .Where(re => re.Index == inputIndex)
                .Select(re => (Redeemer?)re)
                .FirstOrDefault(),
            RedeemerMap map => map.Value
                .Where(dict => dict.Key.Index == inputIndex)
                .Select(e => (Redeemer?)CombineRedeemerEntry(e.Key, e.Value))
                .FirstOrDefault(),
            _ => null
        };
    }

    private static bool Spends(TransactionBody body, TransactionInput input)
    {
        foreach (TransactionInput candidate in body.Inputs)
        {
            if (candidate.TransactionId == input.TransactionId && candidate.Index == input.Index)
            {
                return true;
            }
        }

        return false;
    }

    private static Redeemer CombineRedeemerEntry(RedeemerKey key, RedeemerValue value)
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
