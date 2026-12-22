// Contains code adapted from Blaze (Apache-2.0); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using Chrysalis.Plutus.Types;

namespace Chrysalis.Plutus.Flat;

/// <summary>
/// Encodes a <see cref="Program{TBinder}"/> with DeBruijn indices into Flat-encoded bytes.
/// Implements spec Appendix C.3.
/// </summary>
public static class FlatEncoder
{
    /// <summary>
    /// Encode a UPLC program into Flat-encoded bytes.
    /// </summary>
    public static byte[] EncodeProgram(Program<DeBruijn> program)
    {
        ArgumentNullException.ThrowIfNull(program);
        BitWriter writer = new();

        EncodeNatural(writer, program.Version.Major);
        EncodeNatural(writer, program.Version.Minor);
        EncodeNatural(writer, program.Version.Patch);

        EncodeTerm(writer, program.Term);
        writer.Pad();

        return writer.ToArray();
    }

    // Iterative and depth first, as FlatDecoder.DecodeTerm: no term nesting depth can overflow the stack.
    private static void EncodeTerm(BitWriter writer, Term<DeBruijn> term)
    {
        PooledStack<(Term<DeBruijn>? Term, bool Listed, bool Close)> pending = new(16);
        try
        {
            pending.Push((term, false, false));
            while (pending.Count > 0)
            {
                (Term<DeBruijn>? next, bool listed, bool close) = pending.Pop();
                if (close)
                {
                    writer.PushBit(0);
                    continue;
                }

                if (listed)
                {
                    writer.PushBit(1);
                }

                switch (next)
                {
                    case VarTerm<DeBruijn> v:
                        writer.PushBits(0, 4);
                        EncodeNatural(writer, v.Name.Index);
                        break;

                    case DelayTerm<DeBruijn> d:
                        writer.PushBits(1, 4);
                        pending.Push((d.Body, false, false));
                        break;

                    case LambdaTerm<DeBruijn> l:
                        writer.PushBits(2, 4);
                        pending.Push((l.Body, false, false));
                        break;

                    case ApplyTerm<DeBruijn> a:
                        writer.PushBits(3, 4);
                        pending.Push((a.Argument, false, false));
                        pending.Push((a.Function, false, false));
                        break;

                    case ConstTerm<DeBruijn> c:
                        writer.PushBits(4, 4);
                        EncodeConstantType(writer, c.Value.ConstantType);
                        EncodeConstantValue(writer, c.Value);
                        break;

                    case ForceTerm<DeBruijn> f:
                        writer.PushBits(5, 4);
                        pending.Push((f.Body, false, false));
                        break;

                    case ErrorTerm<DeBruijn>:
                        writer.PushBits(6, 4);
                        break;

                    case BuiltinTerm<DeBruijn> b:
                        writer.PushBits(7, 4);
                        writer.PushBits((int)b.Function, 7);
                        break;

                    case ConstrTerm<DeBruijn> constr:
                        writer.PushBits(8, 4);
                        EncodeNaturalCore(writer, constr.Tag);
                        PushList(ref pending, constr.Fields);
                        break;

                    case CaseTerm<DeBruijn> cs:
                        writer.PushBits(9, 4);
                        PushList(ref pending, cs.Branches);
                        pending.Push((cs.Scrutinee, false, false));
                        break;

                    default:
                        throw new InvalidOperationException($"Flat: cannot encode term {next!.GetType().Name}.");
                }
            }
        }
        finally
        {
            pending.Dispose();
        }
    }

    private static void PushList(ref PooledStack<(Term<DeBruijn>? Term, bool Listed, bool Close)> pending, ImmutableArray<Term<DeBruijn>> terms)
    {
        pending.Push((null, false, true));
        for (int i = terms.Length - 1; i >= 0; i--)
        {
            pending.Push((terms[i], true, false));
        }
    }

    // --- Type encoding (spec C.3.3) ---

    private static void EncodeConstantType(BitWriter writer, ConstantType type)
    {
        EncodeTypeTagList(writer, type);
        writer.PushBit(0);
    }

    // Iterative: no type nesting depth can overflow the stack.
    private static void EncodeTypeTagList(BitWriter writer, ConstantType type)
    {
        PooledStack<ConstantType> pending = new(16);
        try
        {
            pending.Push(type);
            while (pending.Count > 0)
            {
                type = pending.Pop();
                switch (type)
                {
                    case IntegerType:
                        writer.PushBit(1); writer.PushBits(0, 4);
                        break;
                    case ByteStringType:
                        writer.PushBit(1); writer.PushBits(1, 4);
                        break;
                    case StringType:
                        writer.PushBit(1); writer.PushBits(2, 4);
                        break;
                    case UnitType:
                        writer.PushBit(1); writer.PushBits(3, 4);
                        break;
                    case BoolType:
                        writer.PushBit(1); writer.PushBits(4, 4);
                        break;
                    case ListType list:
                        writer.PushBit(1); writer.PushBits(7, 4);
                        writer.PushBit(1); writer.PushBits(5, 4);
                        pending.Push(list.Element);
                        break;
                    case PairType pair:
                        writer.PushBit(1); writer.PushBits(7, 4);
                        writer.PushBit(1); writer.PushBits(7, 4);
                        writer.PushBit(1); writer.PushBits(6, 4);
                        pending.Push(pair.Second);
                        pending.Push(pair.First);
                        break;
                    case DataType:
                        writer.PushBit(1); writer.PushBits(8, 4);
                        break;
                    case Bls12381G1Type:
                        writer.PushBit(1); writer.PushBits(9, 4);
                        break;
                    case Bls12381G2Type:
                        writer.PushBit(1); writer.PushBits(10, 4);
                        break;
                    case Bls12381MlResultType:
                        writer.PushBit(1); writer.PushBits(11, 4);
                        break;
                    case ArrayType arr:
                        writer.PushBit(1); writer.PushBits(7, 4);
                        writer.PushBit(1); writer.PushBits(12, 4);
                        pending.Push(arr.Element);
                        break;
                    case PlutusValueType:
                        writer.PushBit(1); writer.PushBits(13, 4);
                        break;
                    default:
                        throw new InvalidOperationException($"Flat: cannot encode type {type.GetType().Name}.");
                }
            }
        }
        finally
        {
            pending.Dispose();
        }
    }

    // --- Constant value encoding (spec C.3.4) ---

    // Iterative: no list, array or pair nesting depth can overflow the stack.
    private static void EncodeConstantValue(BitWriter writer, Constant value)
    {
        PooledStack<(Constant? Value, bool Listed, bool Close)> pending = new(16);
        try
        {
            pending.Push((value, false, false));
            while (pending.Count > 0)
            {
                (Constant? next, bool listed, bool close) = pending.Pop();
                if (close)
                {
                    writer.PushBit(0);
                    continue;
                }

                if (listed)
                {
                    writer.PushBit(1);
                }

                switch (next)
                {
                    case IntegerConstant i:
                        EncodeInteger(writer, i.Value);
                        break;
                    case ByteStringConstant bs:
                        EncodeByteString(writer, bs.Value.Span);
                        break;
                    case StringConstant s:
                        EncodeByteString(writer, Encoding.UTF8.GetBytes(s.Value));
                        break;
                    case BoolConstant b:
                        writer.PushBit(b.Value ? 1 : 0);
                        break;
                    case UnitConstant:
                        break;
                    case DataConstant d:
                        // PlutusCore/FlatInstances.hs:127, Codec/Extras/FlatViaSerialise.hs:34: Data encodes via serialise (node form).
                        byte[] cborBytes = Cbor.CborWriter.EncodePlutusData(d.Value);
                        EncodeByteString(writer, cborBytes);
                        break;
                    case ListConstant list:
                        pending.Push((null, false, true));
                        for (int li = list.Count - 1; li >= 0; li--)
                        {
                            pending.Push((list.ElementAt(li), true, false));
                        }

                        break;
                    case PairConstant pair:
                        pending.Push((pair.Second, false, false));
                        pending.Push((pair.First, false, false));
                        break;
                    case ArrayConstant arr:
                        pending.Push((null, false, true));
                        for (int ai = arr.Values.Length - 1; ai >= 0; ai--)
                        {
                            pending.Push((arr.Values[ai], true, false));
                        }

                        break;
                    case ValueConstant v:
                        string? violation = v.Value.Violation();
                        if (violation is not null)
                        {
                            throw new InvalidOperationException($"Flat: cannot encode value constant: {violation}.");
                        }
                        foreach (CurrencyEntry currency in v.Value.Entries)
                        {
                            writer.PushBit(1);
                            EncodeByteString(writer, currency.Currency.Span);
                            foreach (TokenEntry token in currency.Tokens)
                            {
                                writer.PushBit(1);
                                EncodeByteString(writer, token.Name.Span);
                                EncodeInteger(writer, token.Quantity);
                            }
                            writer.PushBit(0);
                        }
                        writer.PushBit(0);
                        break;
                    default:
                        // plutus encodes G1, G2 and Miller-loop values with `error` (G1.hs:94, G2.hs:80, Pairing.hs:62).
                        throw new InvalidOperationException($"Flat: cannot encode constant {next!.GetType().Name}.");
                }
            }
        }
        finally
        {
            pending.Dispose();
        }
    }

    // --- Primitive encoders ---

    private static void EncodeNatural(BitWriter writer, int value) => EncodeNaturalCore(writer, (ulong)value);

    internal static void EncodeNaturalCore(BitWriter writer, BigInteger value)
    {
        if (value < 128)
        {
            writer.PushBit(0);
            writer.PushBits((int)value, 7);
            return;
        }

        writer.PushBit(1);
        writer.PushBits((int)(value & 0x7F), 7);
        EncodeNaturalCore(writer, value >> 7);
    }

    internal static void EncodeInteger(BitWriter writer, BigInteger value)
    {
        BigInteger natural = value >= 0 ? value * 2 : (-value * 2) - 1;
        EncodeNaturalCore(writer, natural);
    }

    internal static void EncodeByteString(BitWriter writer, ReadOnlySpan<byte> bytes)
    {
        writer.Pad();

        int offset = 0;
        while (offset < bytes.Length)
        {
            int chunkSize = Math.Min(255, bytes.Length - offset);
            writer.PushByte((byte)chunkSize);
            writer.PushBytes(bytes.Slice(offset, chunkSize));
            offset += chunkSize;
        }
        writer.PushByte(0);
    }
}
