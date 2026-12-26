// Contains code adapted from Blaze (Apache-2.0) and plutuz (MIT), Copyright (c) 2026 UTxO Company; changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using System.Diagnostics;
using System.Numerics;
using System.Text;
using Chrysalis.Plutus.Types;

namespace Chrysalis.Plutus.Cek;

/// <summary>
/// Size measurement for builtin costing.
/// Converts runtime values to cost model input sizes.
/// </summary>
internal static class ExMem
{
    internal static int IntegerExMem(BigInteger n)
    {
        if (n.IsZero)
        {
            return 1;
        }

        long bits = BigInteger.Abs(n).GetBitLength();
        return (int)((bits - 1) / 64) + 1;
    }

    internal static int ByteStringExMem(ReadOnlyMemory<byte> bs) => bs.Length == 0 ? 1 : ((bs.Length - 1) / 8) + 1;

    // D and E count four-byte words; A, B and C count Unicode code points.
    internal static int StringExMem(string s, bool byBytes)
    {
        if (byBytes)
        {
            return Encoding.UTF8.GetByteCount(s) / 4;
        }
        int count = 0;
        foreach (Rune _ in s.EnumerateRunes())
        {
            count++;
        }
        return count;
    }

    // Both data walks stop once the total passes cap, so a total above cap is a lower bound.
    // InOneArray keeps nothing: equalsData is charged for its smaller side only, so what the walk lays out of the other must not stay.
    internal static long DataExMem(UplcData d, long cap)
    {
        long total = 0;
        Stack<UplcData> stack = new();
        stack.Push(d);
        while (stack.Count > 0 && total <= cap)
        {
            UplcData current = stack.Pop();
            total += 4;
            switch (current)
            {
                case UplcDataConstr { InOneArray: var fields }:
                    for (int i = fields.Length - 1; i >= 0; i--)
                    {
                        stack.Push(fields[i]);
                    }

                    break;
                case UplcDataMap { InOneArray: var entries }:
                    for (int i = entries.Length - 1; i >= 0; i--)
                    {
                        stack.Push(entries[i].Value);
                        stack.Push(entries[i].Key);
                    }
                    break;
                case UplcDataList { InOneArray: var values }:
                    for (int i = values.Length - 1; i >= 0; i--)
                    {
                        stack.Push(values[i]);
                    }

                    break;
                case UplcDataInteger integer:
                    total += IntegerExMem(integer.Value);
                    break;
                case UplcDataByteString bs:
                    total += ByteStringExMem(bs.Value);
                    break;
                default:
                    break;
            }
        }
        return total;
    }

    internal static long DataNodeCount(UplcData d, long cap)
    {
        long total = 0;
        Stack<UplcData> stack = new();
        stack.Push(d);
        while (stack.Count > 0 && total <= cap)
        {
            UplcData current = stack.Pop();
            total += 1;
            switch (current)
            {
                case UplcDataConstr constr:
                    for (int i = constr.Fields.Length - 1; i >= 0; i--)
                    {
                        stack.Push(constr.Fields[i]);
                    }

                    break;
                case UplcDataMap map:
                    for (int i = map.Entries.Length - 1; i >= 0; i--)
                    {
                        stack.Push(map.Entries[i].Value);
                        stack.Push(map.Entries[i].Key);
                    }
                    break;
                case UplcDataList list:
                    for (int i = list.Values.Length - 1; i >= 0; i--)
                    {
                        stack.Push(list.Values[i]);
                    }

                    break;
                default:
                    break;
            }
        }
        return total;
    }

    internal static long IntegerCostedLiterally(BigInteger n)
    {
        BigInteger abs = BigInteger.Abs(n);
        return abs > long.MaxValue ? long.MaxValue : (long)abs;
    }

    internal static long ValueSizeExMem(LedgerValue v) => v.Size;

    // floor(log2 n) + 1, and 0 for 0 (ExMemoryUsage.hs).
    private static int LogSize(int n) => n > 0 ? BitOperations.Log2((uint)n) + 1 : 0;

    internal static int ValueMaxDepth(LedgerValue v)
    {
        int outerSize = v.Entries.Length;
        int maxInner = v.MaxTokens;
        return LogSize(outerSize) + LogSize(maxInner);
    }

    // BLS constants
    internal const int G1ExMem = 18;
    internal const int G2ExMem = 36;

    private static long IntSize(CekValue val) => val is VConstant { Value: IntegerConstant i } ? IntegerExMem(i.Value) : 1;

    private static long BsSize(CekValue val) => val is VConstant { Value: ByteStringConstant bs } ? ByteStringExMem(bs.Value) : 0;

    private static long StrSize(CekValue val, bool byBytes) => val is VConstant { Value: StringConstant s } ? StringExMem(s.Value, byBytes) : 0;

    private static long DataSize(CekValue val, long cap) => val is VConstant { Value: DataConstant d } ? DataExMem(d.Value, cap) : 4;

    // equalsData costs the smaller size (minCostStream), which is final once the smaller side is walked whole, so the other is walked no further; both sizes given are that one.
    private static (long X, long Y, long Z) EqualsDataSizes(CekValue a, CekValue b, long cap)
    {
        long x = DataSize(a, cap);
        long smaller = Math.Min(x, DataSize(b, Math.Min(x, cap)));
        return (smaller, smaller, 0);
    }

    private static long ListSizeFromArg(CekValue val) => val is VConstant { Value: ListConstant l } ? l.Count : 0;

    private static long SizeExMemFromArg(CekValue val)
    {
        if (val is not VConstant { Value: IntegerConstant { Value: var n } })
        {
            return 0;
        }
        // NumBytesCostedAsNumWords: ceil(abs(n) / 8), then saturate to Int64.
        if (n.GetBitLength() <= 63)
        {
            long signed = (long)n;
            ulong magnitude = signed < 0 ? (ulong)~signed + 1 : (ulong)signed;
            return (long)((magnitude + 7) / 8);
        }
        BigInteger words = (BigInteger.Abs(n) + 7) / 8;
        return words > long.MaxValue ? long.MaxValue : (long)words;
    }

    private static long IntLiteralValue(CekValue val) => val is VConstant { Value: IntegerConstant i } ? IntegerCostedLiterally(i.Value) : 0;

    private static long ValueSizeFromArg(CekValue val) => val is VConstant { Value: ValueConstant v } ? ValueSizeExMem(v.Value) : 0;

    private static long ValueMaxDepthFromArg(CekValue val) => val is VConstant { Value: ValueConstant v } ? ValueMaxDepth(v.Value) : 0;

    private static long ValueOuterSizeFromArg(CekValue val) => val is VConstant { Value: ValueConstant v } ? v.Value.Entries.Length : 0;

    private static long ValueOuterDepthFromArg(CekValue val) => val is VConstant { Value: ValueConstant v } ? Math.Max(1, LogSize(v.Value.Entries.Length)) : 0;

    private static long DataNodeCountFromArg(CekValue val, long cap) => val is VConstant { Value: DataConstant d } ? DataNodeCount(d.Value, cap) : 0;

    // The builtins whose first size comes from a data walk, cut once it passes the cap.
    internal static bool WalksData(DefaultFunction func) => func is DefaultFunction.EqualsData or DefaultFunction.SerialiseData or DefaultFunction.UnValueData;

    internal static (long X, long Y, long Z) ComputeArgSizes(
        DefaultFunction func, CekValue[] args, bool byBytes, long cap) => func switch
        {
            // 2-arg integer operations: (int, int)
            DefaultFunction.AddInteger or
            DefaultFunction.SubtractInteger or
            DefaultFunction.MultiplyInteger or
            DefaultFunction.DivideInteger or
            DefaultFunction.QuotientInteger or
            DefaultFunction.RemainderInteger or
            DefaultFunction.ModInteger or
            DefaultFunction.EqualsInteger or
            DefaultFunction.LessThanInteger or
            DefaultFunction.LessThanEqualsInteger =>
                (IntSize(args[0]), IntSize(args[1]), 0),

            // 2-arg bytestring operations: (bs, bs)
            DefaultFunction.AppendByteString or
            DefaultFunction.EqualsByteString or
            DefaultFunction.LessThanByteString or
            DefaultFunction.LessThanEqualsByteString =>
                (BsSize(args[0]), BsSize(args[1]), 0),

            // (int, bs)
            DefaultFunction.ConsByteString =>
                (IntSize(args[0]), BsSize(args[1]), 0),

            // (int, int, bs) - slice
            DefaultFunction.SliceByteString =>
                (IntSize(args[0]), IntSize(args[1]), BsSize(args[2])),

            // 1-arg bytestring
            DefaultFunction.LengthOfByteString or
            DefaultFunction.Sha2_256 or
            DefaultFunction.Sha3_256 or
            DefaultFunction.Blake2b_256 or
            DefaultFunction.Blake2b_224 or
            DefaultFunction.Keccak_256 or
            DefaultFunction.Ripemd_160 or
            DefaultFunction.ComplementByteString or
            DefaultFunction.CountSetBits or
            DefaultFunction.FindFirstSetBit =>
                (BsSize(args[0]), 0, 0),

            // (bs, int)
            DefaultFunction.IndexByteString or
            DefaultFunction.ReadBit =>
                (BsSize(args[0]), IntSize(args[1]), 0),

            // (bs, IntegerCostedLiterally)
            DefaultFunction.ShiftByteString or
            DefaultFunction.RotateByteString =>
                (BsSize(args[0]), IntLiteralValue(args[1]), 0),

            // dropList: (IntegerCostedLiterally, list)
            DefaultFunction.DropList =>
                (IntLiteralValue(args[0]), ListSizeFromArg(args[1]), 0),

            // replicateByte: (sizeExMem, int)
            DefaultFunction.ReplicateByte =>
                (SizeExMemFromArg(args[0]), IntSize(args[1]), 0),

            // 3-arg signature verification: (bs, bs, bs)
            DefaultFunction.VerifyEd25519Signature or
            DefaultFunction.VerifyEcdsaSecp256k1Signature or
            DefaultFunction.VerifySchnorrSecp256k1Signature =>
                (BsSize(args[0]), BsSize(args[1]), BsSize(args[2])),

            // 2-arg string operations: (str, str)
            DefaultFunction.AppendString or
            DefaultFunction.EqualsString =>
                (StrSize(args[0], byBytes), StrSize(args[1], byBytes), 0),

            // 1-arg string/bs
            DefaultFunction.EncodeUtf8 => (StrSize(args[0], byBytes), 0, 0),
            DefaultFunction.DecodeUtf8 => (BsSize(args[0]), 0, 0),

            // Constant cost builtins (sizes don't matter)
            DefaultFunction.IfThenElse or
            DefaultFunction.ChooseUnit or
            DefaultFunction.Trace or
            DefaultFunction.FstPair or
            DefaultFunction.SndPair or
            DefaultFunction.ChooseList or
            DefaultFunction.MkCons or
            DefaultFunction.HeadList or
            DefaultFunction.TailList or
            DefaultFunction.NullList or
            DefaultFunction.ChooseData or
            DefaultFunction.ConstrData or
            DefaultFunction.MapData or
            DefaultFunction.ListData or
            DefaultFunction.IData or
            DefaultFunction.BData or
            DefaultFunction.UnConstrData or
            DefaultFunction.UnMapData or
            DefaultFunction.UnListData or
            DefaultFunction.UnIData or
            DefaultFunction.UnBData or
            DefaultFunction.MkPairData or
            DefaultFunction.MkNilData or
            DefaultFunction.MkNilPairData or
            DefaultFunction.Bls12_381_G1_Add or
            DefaultFunction.Bls12_381_G1_Neg or
            DefaultFunction.Bls12_381_G1_Equal or
            DefaultFunction.Bls12_381_G1_Compress or
            DefaultFunction.Bls12_381_G1_Uncompress or
            DefaultFunction.Bls12_381_G2_Add or
            DefaultFunction.Bls12_381_G2_Neg or
            DefaultFunction.Bls12_381_G2_Equal or
            DefaultFunction.Bls12_381_G2_Compress or
            DefaultFunction.Bls12_381_G2_Uncompress or
            DefaultFunction.Bls12_381_MillerLoop or
            DefaultFunction.Bls12_381_MulMlResult or
            DefaultFunction.Bls12_381_FinalVerify or
            DefaultFunction.LengthOfArray or
            DefaultFunction.IndexArray or
            DefaultFunction.AssetCount =>
                (0, 0, 0),

            // (data, data) - equalsData
            DefaultFunction.EqualsData =>
                EqualsDataSizes(args[0], args[1], cap),

            // 1-arg data
            DefaultFunction.SerialiseData =>
                (DataSize(args[0], cap), 0, 0),

            // BLS scalar mul: (int, g1/g2)
            DefaultFunction.Bls12_381_G1_ScalarMul =>
                (IntSize(args[0]), G1ExMem, 0),
            DefaultFunction.Bls12_381_G2_ScalarMul =>
                (IntSize(args[0]), G2ExMem, 0),

            // BLS hash to group: (bs, bs)
            DefaultFunction.Bls12_381_G1_HashToGroup or
            DefaultFunction.Bls12_381_G2_HashToGroup =>
                (BsSize(args[0]), BsSize(args[1]), 0),

            // BLS multi scalar mul: (list, list)
            DefaultFunction.Bls12_381_G1_MultiScalarMul or
            DefaultFunction.Bls12_381_G2_MultiScalarMul =>
                (ListSizeFromArg(args[0]), ListSizeFromArg(args[1]), 0),

            // integerToByteString: (bool, sizeExMem, int)
            DefaultFunction.IntegerToByteString =>
                (1, SizeExMemFromArg(args[1]), IntSize(args[2])),

            // byteStringToInteger: (bool, bs)
            DefaultFunction.ByteStringToInteger =>
                (1, BsSize(args[1]), 0),

            // 3-arg bitwise: (bool, bs, bs)
            DefaultFunction.AndByteString or
            DefaultFunction.OrByteString or
            DefaultFunction.XorByteString =>
                (1, BsSize(args[1]), BsSize(args[2])),

            // writeBits: (bs, list, list)
            DefaultFunction.WriteBits =>
                (BsSize(args[0]), ListSizeFromArg(args[1]), ListSizeFromArg(args[2])),

            // expModInteger: (int, int, int)
            DefaultFunction.ExpModInteger =>
                (IntSize(args[0]), IntSize(args[1]), IntSize(args[2])),

            // listToArray: (list)
            DefaultFunction.ListToArray =>
                (ListSizeFromArg(args[0]), 0, 0),

            // Value operations
            DefaultFunction.InsertCoin =>
                (ValueMaxDepthFromArg(args[3]), 0, 0),
            DefaultFunction.LookupCoin =>
                (BsSize(args[0]), BsSize(args[1]), ValueMaxDepthFromArg(args[2])),
            DefaultFunction.UnionValue =>
                (ValueSizeFromArg(args[0]), ValueSizeFromArg(args[1]), 0),
            DefaultFunction.ValueContains =>
                (ValueSizeFromArg(args[0]), ValueSizeFromArg(args[1]), 0),
            DefaultFunction.ValueData =>
                (ValueSizeFromArg(args[0]), 0, 0),
            DefaultFunction.UnValueData =>
                (DataNodeCountFromArg(args[0], cap), 0, 0),
            DefaultFunction.ScaleValue =>
                (IntSize(args[0]), ValueSizeFromArg(args[1]), 0),

            // Batch 7: multiIndexArray by its index list; policies by the outer size; the filters by their id list and the outer depth
            DefaultFunction.MultiIndexArray =>
                (0, ListSizeFromArg(args[1]), 0),
            DefaultFunction.Policies =>
                (ValueOuterSizeFromArg(args[0]), 0, 0),
            DefaultFunction.KeepPolicies or DefaultFunction.DropPolicies =>
                (ListSizeFromArg(args[0]), ValueOuterDepthFromArg(args[1]), 0),

            _ => throw new UnreachableException($"Builtin {func} has no argument sizes.")
        };
}
