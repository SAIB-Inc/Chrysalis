using System.Runtime.CompilerServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Network.Multiplexer;

namespace Chrysalis.Network.Cbor.LocalStateQuery;

internal static class QueryUnionReader
{
    internal static QueryReq Read(ReadOnlyMemory<byte> data, out int consumed) =>
        TryRead(data, 0, 0, out QueryReq result, out consumed) ? result
        : throw CborError.Decode(data, 0, nameof(QueryReq), "local state query array");

    private static bool TryRead(ReadOnlyMemory<byte> root, int offset, int depth, out QueryReq result, out int consumed)
    {
        result = default;
        consumed = 0;
        ReadOnlyMemory<byte> data = root[offset..];
        ReadOnlySpan<byte> rest = data.Span;
        if (!TryArray(ref rest, out int count) || count == 0 || !NetworkUnionPrefix.TrySkipTag(ref rest)
            || !NetworkUnionPrefix.TryHead(ref rest, out byte initial, out ulong argument) || initial >> 5 > 1)
        {
            return false;
        }

        int prefix = data.Length - rest.Length;
        bool unsigned = initial >> 5 == 0;
        bool nestedIndefinite = depth > 0 && count < 0;
        if (!nestedIndefinite && argument <= int.MaxValue && count is 1 or 2 or -1
            && TryChild(root, offset + prefix, depth, count, out QueryReq? child, out int childLength)
            && (count >= 0 || (prefix + childLength < data.Length && data.Span[prefix + childLength] == 0xFF)))
        {
            consumed = prefix + childLength + (count < 0 ? 1 : 0);
            int selector = unsigned ? (int)argument : -1 - (int)argument;
            result = new BaseQuery(selector, child) { Raw = data[..consumed], IsIndefinite = count < 0 };
            return true;
        }

        if (!unsigned)
        {
            return false;
        }

        if (argument is 6 or 15 && count is 2 or -1 && TryCollection(rest, argument == 6, count < 0))
        {
            result = argument == 6 ? UtxoByAddressQuery.Read(data, out consumed) : UtxoByTxInQuery.Read(data, out consumed);
            return true;
        }

        if (nestedIndefinite)
        {
            return false;
        }

        result = GlobalQuery.Read(data, out consumed);
        return true;
    }

    private static bool TryChild(ReadOnlyMemory<byte> root, int offset, int depth, int count, out QueryReq? child, out int consumed)
    {
        child = null;
        consumed = 0;
        if (count == 1) { return true; }
        if (offset < root.Length && root.Span[offset] is 0xF6 or 0xF7) { consumed = 1; return true; }
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw CborError.Decode(root, offset, nameof(QueryReq), "query nesting within the available stack");
        }
        if (!TryRead(root, offset, depth + 1, out QueryReq present, out consumed)) { return false; }
        child = present;
        return true;
    }

    private static bool TryCollection(ReadOnlySpan<byte> data, bool addresses, bool expectOuterBreak)
    {
        if (!TryArray(ref data, out int count)) { return false; }
        while (count > 0 || (count < 0 && !data.IsEmpty && data[0] != 0xFF))
        {
            if (!(addresses ? TryAddress(ref data) : TryTxIn(ref data))) { return false; }
            if (count > 0) { count--; }
        }
        if (count < 0 && !TryBreak(ref data)) { return false; }
        return !expectOuterBreak || (!data.IsEmpty && data[0] == 0xFF);
    }

    private static bool TryAddress(ref ReadOnlySpan<byte> data) =>
        NetworkUnionPrefix.TrySkipTag(ref data) && !data.IsEmpty && data[0] >> 5 == 2 && TrySkipField(ref data);

    private static bool TryTxIn(ref ReadOnlySpan<byte> data) =>
        TryArray(ref data, out int count) && count is 2 or -1 && TrySkipField(ref data) && TrySkipField(ref data)
        && (count == 2 || TryBreak(ref data));

    private static bool TryBreak(ref ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || data[0] != 0xFF) { return false; }
        data = data[1..];
        return true;
    }

    private static bool TrySkipField(ref ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) { return false; }
        if (data[0] == 0xFF) { data = data[1..]; return true; } // SAIB's lazy SkipDataItem consumes a root break.
        int length = CborFrameScanner.GetFrameLength(data);
        if (length > 0) { data = data[length..]; return true; }
        return false;
    }

    internal static bool TryArray(ref ReadOnlySpan<byte> data, out int count)
    {
        count = 0;
        if (!NetworkUnionPrefix.TrySkipTag(ref data) || data.IsEmpty || data[0] >> 5 != 4)
        {
            return false;
        }
        if (data[0] == 0x9F)
        {
            data = data[1..];
            count = -1;
            return true;
        }
        if (!NetworkUnionPrefix.TryHead(ref data, out _, out ulong argument) || argument > int.MaxValue)
        {
            return false;
        }
        count = (int)argument;
        return true;
    }
}
