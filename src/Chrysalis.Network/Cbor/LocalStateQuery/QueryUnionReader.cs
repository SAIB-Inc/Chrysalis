using System.Runtime.CompilerServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Network.Multiplexer;

namespace Chrysalis.Network.Cbor.LocalStateQuery;

internal static class QueryUnionReader
{
    private const int Unscanned = -1;
    private const int NoFrame = -2;

    internal static QueryReq Read(ReadOnlyMemory<byte> data, out int consumed) =>
        TryRead(data, 0, Unscanned, out QueryReq result, out consumed) ? result
        : throw CborError.Decode(data, 0, nameof(QueryReq), "local state query array");

    private static bool TryRead(ReadOnlyMemory<byte> root, int offset, int end, out QueryReq result, out int consumed)
    {
        result = default;
        consumed = 0;
        ReadOnlyMemory<byte> data = root[offset..(end >= 0 ? end : root.Length)];
        ReadOnlySpan<byte> rest = data.Span;
        if (!TryArray(ref rest, out int count) || count == 0 || !NetworkUnionPrefix.TrySkipTag(ref rest)
            || !NetworkUnionPrefix.TryHead(ref rest, out byte initial, out ulong argument) || initial >> 5 > 1)
        {
            return false;
        }

        int prefix = data.Length - rest.Length;
        if (end == Unscanned && count > 1)
        {
            int frameLength = CborFrameScanner.GetFrameLength(data.Span);
            end = frameLength > 0 ? offset + frameLength : NoFrame;
            if (end >= 0)
            {
                data = root[offset..end];
                rest = data.Span[prefix..];
            }
        }

        bool framed = end >= 0;
        bool unsigned = initial >> 5 == 0;
        // BaseQuery has one optional field and precedes the list and global arms.
        // Scan at most once: definite 2-field wrappers pass end; indefinite levels inside a frame drop to NoFrame.
        if ((!framed || count <= 2) && argument <= int.MaxValue
            && TryChild(root, offset + prefix, count, framed ? (count == 2 ? end : NoFrame) : end, out QueryReq? child, out int childLength))
        {
            consumed = prefix + childLength + (count < 0 && prefix + childLength < data.Length && data.Span[prefix + childLength] == 0xFF ? 1 : 0);
            if (!framed || consumed == data.Length)
            {
                int selector = unsigned ? (int)argument : -1 - (int)argument;
                result = new BaseQuery(selector, child) { Raw = data[..consumed], IsIndefinite = count < 0 };
                return true;
            }
            consumed = 0;
        }

        if (!unsigned)
        {
            return false;
        }
        if (count is 2 or -1)
        {
            if ((!framed || count > 0 || (rest.Length > 0 && rest[^1] == 0xFF))
                && TryCollection(framed && count < 0 ? rest[..^1] : rest, framed, !framed && count < 0, out bool isAddressList))
            {
                result = isAddressList ? UtxoByAddressQuery.Read(data, out consumed) : UtxoByTxInQuery.Read(data, out consumed);
                return true;
            }
            ReadOnlySpan<byte> elements = rest;
            if (count < 0 && offset == 0 && end == Unscanned
                && TryArray(ref elements, out int elementCount) && elementCount != 0
                && !elements.IsEmpty && elements[0] >> 5 == 4
                && CborFrameScanner.GetFrameLength(rest) is > 0 and int argumentLength
                && argumentLength < rest.Length && rest[argumentLength] == 0xFF)
            {
                consumed = prefix + argumentLength + 1;
                result = new GlobalQuery(argument, data[..consumed], data.Slice(prefix, argumentLength), 1, true);
                return true;
            }
        }

        if (framed && count > 1)
        {
            consumed = data.Length;
            result = new GlobalQuery(argument, data, data[prefix..], count - 1, false);
            return true;
        }

        result = GlobalQuery.FromPrefix(argument, data, prefix, count < 0, out consumed);
        if (framed && consumed != data.Length)
        {
            result = default;
            consumed = 0;
            return false;
        }
        return true;
    }

    private static bool TryChild(ReadOnlyMemory<byte> root, int offset, int count, int end, out QueryReq? child, out int consumed)
    {
        child = null;
        consumed = 0;
        if (count == 1) { return true; }
        int limit = end >= 0 ? end : root.Length;
        if (offset < limit && root.Span[offset] is 0xF6 or 0xF7) { consumed = 1; return true; }
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw CborError.Decode(root, offset, nameof(QueryReq), "query nesting within the available stack");
        }
        if (!TryRead(root, offset, end, out QueryReq present, out consumed)) { return false; }
        child = present;
        return true;
    }

    private static bool TryCollection(ReadOnlySpan<byte> data, bool requireExactEnd, bool expectOuterBreak, out bool isAddressList)
    {
        isAddressList = true; // Both readers accept empty lists; address wins.
        if (!TryArray(ref data, out int count)) { return false; }
        if (count > 0 || (count < 0 && !data.IsEmpty && data[0] != 0xFF))
        {
            ReadOnlySpan<byte> first = data;
            if (!NetworkUnionPrefix.TrySkipTag(ref first) || first.IsEmpty || first[0] >> 5 is not (2 or 4)) { return false; }
            isAddressList = first[0] >> 5 == 2;
            do
            {
                if (!(isAddressList ? TryAddress(ref data) : TryTxIn(ref data))) { return false; }
                if (count > 0) { count--; }
            }
            while (count > 0 || (count < 0 && !data.IsEmpty && data[0] != 0xFF));
        }
        if (count < 0 && !TryBreak(ref data)) { return false; }
        return expectOuterBreak ? !data.IsEmpty && data[0] == 0xFF : !requireExactEnd || data.IsEmpty;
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
        return length < 0 && TrySkipLegacySimpleValue(ref data);
    }

    private static bool TrySkipLegacySimpleValue(ref ReadOnlySpan<byte> data)
    {
        // Match SAIB's lazy SkipDataItem on legacy two-byte simple values (0xF8 < 32), root or nested.
        ReadOnlySpan<byte> rest = data;
        Stack<int> pending = new();
        pending.Push(1);
        while (pending.Count > 0)
        {
            int top = pending.Pop();
            if (rest.IsEmpty) { return false; }
            if (rest[0] == 0xFF)
            {
                if (top is not (-1 or -2)) { return false; }
                rest = rest[1..];
                continue;
            }
            if (top > 1) { pending.Push(top - 1); }
            else if (top < 0) { pending.Push(top == -1 ? -1 : top == -2 ? -3 : -2); }
            int major = rest[0] >> 5;
            if (major is 0 or 1 or 6)
            {
                if (!NetworkUnionPrefix.TryHead(ref rest, out _, out _)) { return false; }
                if (major == 6) { pending.Push(1); }
            }
            else if (major is 2 or 3)
            {
                int length = CborFrameScanner.GetFrameLength(rest);
                if (length <= 0) { return false; }
                rest = rest[length..];
            }
            else if (major is 4 or 5)
            {
                ulong mult = major == 5 ? 2UL : 1UL;
                if (rest[0] == (major == 4 ? 0x9F : 0xBF)) { rest = rest[1..]; pending.Push(major == 4 ? -1 : -2); }
                else if (NetworkUnionPrefix.TryHead(ref rest, out _, out ulong n) && n <= (ulong)rest.Length / mult)
                {
                    if (n != 0) { pending.Push((int)(n * mult)); }
                }
                else { return false; }
            }
            else
            {
                int info = rest[0] & 31;
                int width = info < 24 ? 1 : info <= 27 ? 1 + (1 << (info - 24)) : 0;
                if (width == 0 || rest.Length < width) { return false; }
                rest = rest[width..];
            }
        }
        data = rest;
        return true;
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
