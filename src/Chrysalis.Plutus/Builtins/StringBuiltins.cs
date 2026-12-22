// Contains code adapted from Blaze (Apache-2.0); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using System.Text;
using System.Text.Unicode;
using Chrysalis.Plutus.Cek;
using static Chrysalis.Plutus.Builtins.BuiltinHelpers;

namespace Chrysalis.Plutus.Builtins;

internal static class StringBuiltins
{
    internal static CekValue AppendString(CekValue[] args) => StringResult(UnwrapString(args[0]) + UnwrapString(args[1]));

    internal static CekValue EqualsString(CekValue[] args) => BoolResult(UnwrapString(args[0]) == UnwrapString(args[1]));

    internal static CekValue EncodeUtf8(CekValue[] args) => ByteStringResult(Encoding.UTF8.GetBytes(UnwrapString(args[0])));

    internal static CekValue DecodeUtf8(CekValue[] args)
    {
        ReadOnlyMemory<byte> bs = UnwrapByteString(args[0]);
        return Utf8.IsValid(bs.Span)
            ? StringResult(Encoding.UTF8.GetString(bs.Span))
            : throw new EvaluationException("decodeUtf8: invalid UTF-8 byte sequence");
    }
}
