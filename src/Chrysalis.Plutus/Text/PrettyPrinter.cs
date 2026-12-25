// Contains code adapted from Blaze (Apache-2.0); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Chrysalis.Plutus.Types;

namespace Chrysalis.Plutus.Text;

/// <summary>
/// Prints UPLC terms and programs as UPLC text that <see cref="UplcParser.ParseToDeBruijn(string)"/> reads back as the same term.
/// Ported from blaze-plutus pretty.ts.
/// </summary>
/// <remarks>
/// A lambda is named <c>i</c> and the number of lambdas around it, and a variable takes the name of the lambda its
/// index points to: <c>(lam i0 (lam i1 [i0 i1]))</c>. A variable whose index points past the outermost lambda is named
/// <c>free</c> and how far past (<c>free1</c> one past), and one whose index is below 1 the name of a lambda that does
/// not enclose it; both stay free, and <see cref="UplcParser.ParseToDeBruijn(string)"/> refuses them as it refuses any
/// free name. Numbers ignore the thread's culture. Printing runs on a thread of its own with a 256 MiB stack, as parsing does.
/// </remarks>
public static class PrettyPrinter
{
    /// <summary>
    /// Prints a DeBruijn-indexed term as UPLC text.
    /// </summary>
    /// <exception cref="InsufficientExecutionStackException">The term is nested deeper than the 256 MiB stack of this call holds.</exception>
    public static string Print(Term<DeBruijn> term)
    {
        ArgumentNullException.ThrowIfNull(term);
        return UplcParser.OnLargeStack(() =>
        {
            StringBuilder sb = new();
            PrintTerm(sb, term, 0);
            return sb.ToString();
        });
    }

    /// <summary>
    /// Prints a DeBruijn-indexed program as UPLC text.
    /// </summary>
    /// <exception cref="InsufficientExecutionStackException">The program is nested deeper than the 256 MiB stack of this call holds.</exception>
    public static string Print(Program<DeBruijn> program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return UplcParser.OnLargeStack(() =>
        {
            StringBuilder sb = new();
            ProgramVersion version = program.Version;
            _ = sb.Append(CultureInfo.InvariantCulture, $"(program {version.Major}.{version.Minor}.{version.Patch} ");
            PrintTerm(sb, program.Term, 0);
            _ = sb.Append(')');
            return sb.ToString();
        });
    }

    // depth is the number of lambdas around the term.
    private static void PrintTerm(StringBuilder sb, Term<DeBruijn> term, int depth)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        switch (term)
        {
            case VarTerm<DeBruijn> v:
                PrintName(sb, (long)depth - v.Name.Index);
                break;

            case LambdaTerm<DeBruijn> lam:
                _ = sb.Append("(lam ");
                PrintName(sb, depth);
                _ = sb.Append(' ');
                PrintTerm(sb, lam.Body, depth + 1);
                _ = sb.Append(')');
                break;

            case ApplyTerm<DeBruijn> app:
                _ = sb.Append('[');
                PrintTerm(sb, app.Function, depth);
                _ = sb.Append(' ');
                PrintTerm(sb, app.Argument, depth);
                _ = sb.Append(']');
                break;

            case DelayTerm<DeBruijn> delay:
                _ = sb.Append("(delay ");
                PrintTerm(sb, delay.Body, depth);
                _ = sb.Append(')');
                break;

            case ForceTerm<DeBruijn> force:
                _ = sb.Append("(force ");
                PrintTerm(sb, force.Body, depth);
                _ = sb.Append(')');
                break;

            case ConstrTerm<DeBruijn> constr:
                _ = sb.Append("(constr ");
                _ = sb.Append(constr.Tag.ToString(CultureInfo.InvariantCulture));
                foreach (Term<DeBruijn> field in constr.Fields)
                {
                    _ = sb.Append(' ');
                    PrintTerm(sb, field, depth);
                }
                _ = sb.Append(')');
                break;

            case CaseTerm<DeBruijn> caseTerm:
                _ = sb.Append("(case ");
                PrintTerm(sb, caseTerm.Scrutinee, depth);
                foreach (Term<DeBruijn> branch in caseTerm.Branches)
                {
                    _ = sb.Append(' ');
                    PrintTerm(sb, branch, depth);
                }
                _ = sb.Append(')');
                break;

            case ConstTerm<DeBruijn> con:
                _ = sb.Append("(con ");
                PrintConstant(sb, con.Value);
                _ = sb.Append(')');
                break;

            case BuiltinTerm<DeBruijn> builtin:
                _ = sb.Append("(builtin ");
                _ = sb.Append(BuiltinNames.GetName(builtin.Function));
                _ = sb.Append(')');
                break;

            case ErrorTerm<DeBruijn>:
                _ = sb.Append("(error)");
                break;
            default:
                throw new InvalidOperationException($"UPLC text: cannot print {term.GetType().Name}.");
        }
    }

    // The name of the lambda at this level, the outermost being 0; a level below 0 lies past the outermost lambda.
    private static void PrintName(StringBuilder sb, long level) =>
        _ = sb.Append(level >= 0 ? "i" : "free").Append(Math.Abs(level).ToString(CultureInfo.InvariantCulture));

    // A constant after "con": its type once, then its value; a data value stands in brackets here and bare inside a list or pair.
    private static void PrintConstant(StringBuilder sb, Constant constant)
    {
        PrintType(sb, constant.ConstantType);
        _ = sb.Append(' ');
        if (constant is DataConstant data)
        {
            _ = sb.Append('(');
            PrintPlutusData(sb, data.Value);
            _ = sb.Append(')');
        }
        else
        {
            PrintValue(sb, constant);
        }
    }

    // A constant's value without its type, as plutus writes the items of a list, array or pair.
    private static void PrintValue(StringBuilder sb, Constant constant)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        switch (constant)
        {
            case IntegerConstant c:
                _ = sb.Append(c.Value.ToString(CultureInfo.InvariantCulture));
                break;

            case ByteStringConstant c:
                _ = sb.Append('#');
                AppendHex(sb, c.Value.Span);
                break;

            case StringConstant c:
                _ = sb.Append('"');
                AppendEscaped(sb, c.Value);
                _ = sb.Append('"');
                break;

            case BoolConstant c:
                _ = sb.Append(c.Value ? "True" : "False");
                break;

            case UnitConstant:
                _ = sb.Append("()");
                break;

            case DataConstant c:
                PrintPlutusData(sb, c.Value);
                break;

            case ListConstant c:
                _ = sb.Append('[');
                for (int i = 0; i < c.Count; i++)
                {
                    if (i > 0)
                    {
                        _ = sb.Append(", ");
                    }

                    PrintValue(sb, c.ElementAt(i));
                }
                _ = sb.Append(']');
                break;

            case ArrayConstant c:
                _ = sb.Append('[');
                for (int i = 0; i < c.Values.Length; i++)
                {
                    if (i > 0)
                    {
                        _ = sb.Append(", ");
                    }

                    PrintValue(sb, c.Values[i]);
                }
                _ = sb.Append(']');
                break;

            case PairConstant c:
                _ = sb.Append('(');
                PrintValue(sb, c.First);
                _ = sb.Append(", ");
                PrintValue(sb, c.Second);
                _ = sb.Append(')');
                break;

            case Bls12381G1Constant c:
                _ = sb.Append("0x");
                AppendHex(sb, c.Value.Span);
                break;

            case Bls12381G2Constant c:
                _ = sb.Append("0x");
                AppendHex(sb, c.Value.Span);
                break;

            case Bls12381MlResultConstant:
                _ = sb.Append("...");
                break;

            case ValueConstant c:
                _ = sb.Append('[');
                for (int i = 0; i < c.Value.Entries.Length; i++)
                {
                    if (i > 0)
                    {
                        _ = sb.Append(", ");
                    }
                    CurrencyEntry entry = c.Value.Entries[i];
                    _ = sb.Append("(#");
                    AppendHex(sb, entry.Currency.Span);
                    _ = sb.Append(", [");
                    for (int j = 0; j < entry.Tokens.Length; j++)
                    {
                        if (j > 0)
                        {
                            _ = sb.Append(", ");
                        }
                        TokenEntry tok = entry.Tokens[j];
                        _ = sb.Append("(#");
                        AppendHex(sb, tok.Name.Span);
                        _ = sb.Append(", ");
                        _ = sb.Append(tok.Quantity.ToString(CultureInfo.InvariantCulture));
                        _ = sb.Append(')');
                    }
                    _ = sb.Append("])");
                }
                _ = sb.Append(']');
                break;
            default:
                throw new InvalidOperationException($"UPLC text: cannot print {constant.GetType().Name}.");
        }
    }

    private static void PrintType(StringBuilder sb, ConstantType type)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        switch (type)
        {
            case IntegerType: _ = sb.Append("integer"); break;
            case ByteStringType: _ = sb.Append("bytestring"); break;
            case StringType: _ = sb.Append("string"); break;
            case BoolType: _ = sb.Append("bool"); break;
            case UnitType: _ = sb.Append("unit"); break;
            case DataType: _ = sb.Append("data"); break;
            case Bls12381G1Type: _ = sb.Append("bls12_381_G1_element"); break;
            case Bls12381G2Type: _ = sb.Append("bls12_381_G2_element"); break;
            case Bls12381MlResultType: _ = sb.Append("bls12_381_mlresult"); break;
            case PlutusValueType: _ = sb.Append("value"); break;
            case ListType lt:
                _ = sb.Append("(list ");
                PrintType(sb, lt.Element);
                _ = sb.Append(')');
                break;
            case ArrayType at:
                _ = sb.Append("(array ");
                PrintType(sb, at.Element);
                _ = sb.Append(')');
                break;
            case PairType pt:
                _ = sb.Append("(pair ");
                PrintType(sb, pt.First);
                _ = sb.Append(' ');
                PrintType(sb, pt.Second);
                _ = sb.Append(')');
                break;
            default:
                throw new InvalidOperationException($"UPLC text: cannot print {type.GetType().Name}.");
        }
    }

    private static void PrintPlutusData(StringBuilder sb, UplcData data)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        switch (data)
        {
            case UplcDataInteger d:
                _ = sb.Append("I ");
                _ = sb.Append(d.Value.ToString(CultureInfo.InvariantCulture));
                break;

            case UplcDataByteString d:
                _ = sb.Append("B #");
                AppendHex(sb, d.Value.Span);
                break;

            case UplcDataList d:
                _ = sb.Append("List [");
                for (int i = 0; i < d.Values.Length; i++)
                {
                    if (i > 0)
                    {
                        _ = sb.Append(", ");
                    }

                    PrintPlutusData(sb, d.Values[i]);
                }
                _ = sb.Append(']');
                break;

            case UplcDataMap d:
                _ = sb.Append("Map [");
                for (int i = 0; i < d.Entries.Length; i++)
                {
                    if (i > 0)
                    {
                        _ = sb.Append(", ");
                    }

                    _ = sb.Append('(');
                    PrintPlutusData(sb, d.Entries[i].Key);
                    _ = sb.Append(", ");
                    PrintPlutusData(sb, d.Entries[i].Value);
                    _ = sb.Append(')');
                }
                _ = sb.Append(']');
                break;

            case UplcDataConstr d:
                _ = sb.Append("Constr ");
                _ = sb.Append(d.Tag.ToString(CultureInfo.InvariantCulture));
                _ = sb.Append(" [");
                for (int i = 0; i < d.Fields.Length; i++)
                {
                    if (i > 0)
                    {
                        _ = sb.Append(", ");
                    }

                    PrintPlutusData(sb, d.Fields[i]);
                }
                _ = sb.Append(']');
                break;
            default:
                throw new InvalidOperationException($"UPLC text: cannot print {data.GetType().Name}.");
        }
    }

    private static void AppendHex(StringBuilder sb, ReadOnlySpan<byte> bytes) => _ = sb.Append(Convert.ToHexStringLower(bytes));

    private static void AppendEscaped(StringBuilder sb, string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            switch (c)
            {
                case '\\': _ = sb.Append("\\\\"); break;
                case '"': _ = sb.Append("\\\""); break;
                case '\n': _ = sb.Append("\\n"); break;
                case '\t': _ = sb.Append("\\t"); break;
                case '\r': _ = sb.Append("\\r"); break;
                case '\a': _ = sb.Append("\\a"); break;
                case '\b': _ = sb.Append("\\b"); break;
                case '\f': _ = sb.Append("\\f"); break;
                case '\v': _ = sb.Append("\\v"); break;
                case '\x7f': _ = sb.Append("\\DEL"); break;
                default:
                    if (c < 0x20)
                    {
                        _ = sb.Append("\\x");
                        _ = sb.Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));

                        // The lexer, as Haskell, reads every hex digit that follows an escape; \& ends it.
                        if (i + 1 < s.Length && char.IsAsciiHexDigit(s[i + 1]))
                        {
                            _ = sb.Append("\\&");
                        }
                    }
                    else
                    {
                        _ = sb.Append(c);
                    }
                    break;
            }
        }
    }
}
