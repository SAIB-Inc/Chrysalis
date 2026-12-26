// Contains code adapted from Blaze (Apache-2.0); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using Chrysalis.Plutus.Cek;
using Chrysalis.Plutus.Types;
using static Chrysalis.Plutus.Builtins.BuiltinHelpers;

namespace Chrysalis.Plutus.Builtins;

internal static class DataBuiltins
{
    // BuiltinBounds has checked the type of the list. Constr, Map and List wrap and unwrap one list, as in the node (Default/Builtins.hs:1763-1838).
    internal static CekValue ConstrData(CekValue[] args) => DataResult(new UplcDataConstr(UnwrapInteger(args[0]), UnwrapListConstant(args[1])));

    internal static CekValue MapData(CekValue[] args) => DataResult(new UplcDataMap(UnwrapListConstant(args[0])));

    internal static CekValue ListData(CekValue[] args) => DataResult(new UplcDataList(UnwrapListConstant(args[0])));

    internal static CekValue IData(CekValue[] args) => DataResult(new UplcDataInteger(UnwrapInteger(args[0])));

    internal static CekValue BData(CekValue[] args) => DataResult(new UplcDataByteString(UnwrapByteString(args[0])));

    internal static CekValue UnConstrData(CekValue[] args)
    {
        UplcData d = UnwrapData(args[0]);
        if (d is not UplcDataConstr constr)
        {
            throw new EvaluationException(
                $"unConstrData: expected constr data, got {d.GetType().Name}");
        }

        return new VConstant(new PairConstant(
            ConstantType.PlutusInteger,
            new ListType(ConstantType.PlutusData),
            new IntegerConstant(constr.Tag),
            constr.List));
    }

    internal static CekValue UnMapData(CekValue[] args)
    {
        UplcData d = UnwrapData(args[0]);
        if (d is not UplcDataMap map)
        {
            throw new EvaluationException(
                $"unMapData: expected map data, got {d.GetType().Name}");
        }

        return new VConstant(map.List);
    }

    internal static CekValue UnListData(CekValue[] args)
    {
        UplcData d = UnwrapData(args[0]);
        if (d is not UplcDataList list)
        {
            throw new EvaluationException(
                $"unListData: expected list data, got {d.GetType().Name}");
        }

        return new VConstant(list.List);
    }

    internal static CekValue UnIData(CekValue[] args)
    {
        UplcData d = UnwrapData(args[0]);
        return d is not UplcDataInteger i
            ? throw new EvaluationException(
                $"unIData: expected integer data, got {d.GetType().Name}")
            : IntegerResult(i.Value);
    }

    internal static CekValue UnBData(CekValue[] args)
    {
        UplcData d = UnwrapData(args[0]);
        return d is not UplcDataByteString bs
            ? throw new EvaluationException(
                $"unBData: expected bytestring data, got {d.GetType().Name}")
            : ByteStringResult(bs.Value);
    }

    internal static CekValue EqualsData(CekValue[] args) => BoolResult(UnwrapData(args[0]).Equals(UnwrapData(args[1])));

    internal static CekValue ChooseData(CekValue[] args)
    {
        UplcData d = UnwrapData(args[0]);
        return d switch
        {
            UplcDataConstr => args[1],
            UplcDataMap => args[2],
            UplcDataList => args[3],
            UplcDataInteger => args[4],
            UplcDataByteString => args[5],
            _ => throw new EvaluationException(
                $"chooseData: unknown data type {d.GetType().Name}")
        };
    }

    internal static CekValue MkPairData(CekValue[] args)
    {
        UplcData a = UnwrapData(args[0]);
        UplcData b = UnwrapData(args[1]);
        return new VConstant(new PairConstant(
            ConstantType.PlutusData,
            ConstantType.PlutusData,
            new DataConstant(a),
            new DataConstant(b)));
    }

    internal static CekValue MkNilData(CekValue[] args)
    {
        UnwrapUnit(args[0]);
        return new VConstant(new ListConstant(ConstantType.PlutusData, []));
    }

    internal static CekValue MkNilPairData(CekValue[] args)
    {
        UnwrapUnit(args[0]);
        return new VConstant(new ListConstant(
            new PairType(ConstantType.PlutusData, ConstantType.PlutusData), []));
    }

    internal static CekValue SerialiseData(CekValue[] args)
    {
        UplcData d = UnwrapData(args[0]);
        byte[] encoded = d.ToCbor();
        return ByteStringResult(encoded);
    }
}
