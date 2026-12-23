// Contains code adapted from Blaze (Apache-2.0); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using System.Collections.Immutable;
using System.Numerics;

namespace Chrysalis.Plutus.Types;

/// <summary>
/// UplcData — the universal data encoding for Cardano smart contracts.
/// A recursive 5-variant type used for datums, redeemers, and script contexts.
/// Encoded as CBOR on-chain (spec Appendix B).
/// </summary>
public abstract record UplcData
{
    /// <summary>Reads data from its CBOR bytes, as the node does.</summary>
    /// <param name="data">The CBOR bytes of one data item.</param>
    /// <returns>The data.</returns>
    public static UplcData FromCbor(ReadOnlyMemory<byte> data) => Cbor.CborReader.Decode(data);

    /// <summary>Writes the data as CBOR bytes, as the node's serialiseData does.</summary>
    /// <returns>The CBOR bytes.</returns>
    public byte[] ToCbor() => Cbor.CborWriter.Encode(this);
}

/// <summary>Constructor application: a tag index plus a list of fields.</summary>
public sealed record UplcDataConstr(BigInteger Tag, ImmutableArray<UplcData> Fields) : UplcData;

/// <summary>An association list of key-value pairs.</summary>
public sealed record UplcDataMap(ImmutableArray<(UplcData Key, UplcData Value)> Entries) : UplcData;

/// <summary>A list of data values.</summary>
public sealed record UplcDataList(ImmutableArray<UplcData> Values) : UplcData;

/// <summary>An arbitrary-precision integer.</summary>
public sealed record UplcDataInteger(BigInteger Value) : UplcData;

/// <summary>A byte string.</summary>
public sealed record UplcDataByteString(ReadOnlyMemory<byte> Value) : UplcData;

/// <summary>Indexes a container's immediate children in walk order (list items, constr fields, or map key/value pairs).</summary>
internal static class DataItems
{
    internal static int Count(UplcData data) => data switch
    {
        UplcDataList list => list.Values.Length,
        UplcDataConstr constr => constr.Fields.Length,
        UplcDataMap map => map.Entries.Length * 2,
        _ => 0
    };

    internal static UplcData At(UplcData data, int index) => data switch
    {
        UplcDataList list => list.Values[index],
        UplcDataConstr constr => constr.Fields[index],
        UplcDataMap map => (index & 1) == 0 ? map.Entries[index >> 1].Key : map.Entries[index >> 1].Value,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };
}
