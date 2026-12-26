using Chrysalis.Codec.Test;
using Chrysalis.Plutus.Builtins;
using Chrysalis.Plutus.Cek;
using Chrysalis.Plutus.Text;
using Chrysalis.Plutus.Types;
using Xunit;

namespace Chrysalis.Plutus.Test;

// In plutus mkCons is x : xs, and Constr, Map and List wrap and unwrap one list (Default/Builtins.hs:1695-1713, :1763-1838),
// so their price does not follow its length (builtinCostModelE.json: constant_cost).
public sealed class SharedListTests
{
    // Each row is the node's own encoding of List, Map or Constr 0 (PlutusCore/Data.hs:146-164; a list that holds items is 9f ... ff by serialise-0.2.6.1 Class.hs:174-184), so it is also what the data made here must write.
    [Theory]
    [InlineData("9f000102ff")]
    [InlineData("a2010203a0")]
    [InlineData("d8799f000102ff")]
    public void DataAndItsListAreOne(string cbor)
    {
        UplcData read = UplcData.FromCbor(Convert.FromHexString(cbor));
        ListConstant list = Unwrap(read);
        Assert.Same(list, Unwrap(read));
        Assert.Same(list, Unwrap(Wrap(read, list)));

        UplcData made = Wrap(read, list.Drop(1).Cons(list.Head));
        Assert.Equal(cbor, Convert.ToHexStringLower(made.ToCbor()));
        Assert.Equal(read, made);
        Assert.Equal(read.GetHashCode(), made.GetHashCode());
        Assert.Equal(list, Unwrap(made));
        Assert.Equal(list.GetHashCode(), Unwrap(made).GetHashCode());
    }

    // == on two ImmutableArrays asks for one and the same array, so a read that copies fails.
    [Fact]
    public void ItemsAreLaidOutOnFirstReadAndKept()
    {
        ListConstant list = new ListConstant(ConstantType.PlutusData, [new DataConstant(One)]).Cons(new DataConstant(One));
        ListConstant pairs = new ListConstant(PairOfData.ConstantType, []).Cons(PairOfData);
        UplcDataConstr constr = new(0, list);
        UplcDataMap map = new(pairs);
        UplcDataList data = new(list);
        Assert.True(list.Values == list.Values);
        Assert.True(constr.Fields == constr.Fields);
        Assert.True(map.Entries == map.Entries);
        Assert.True(data.Values == data.Values);

        // A copy with other items holds those, in both of its forms.
        _ = Assert.Single((list with { Values = [new DataConstant(One)] }).Values);
        _ = Assert.Single((constr with { Fields = [One] }).List.Values);
        _ = Assert.Single((data with { Values = [One] }).List.Values);
        Assert.Empty((map with { Entries = [] }).List.Values);
        Assert.Empty(list.Drop(2).Values);
        Assert.Equal(3, list.Cons(new DataConstant(One)).Values.Length);
        Assert.Equal(new UplcDataConstr(3, [One, One]), constr with { Tag = 3 });
    }

    // A list built by hand may hold items that are not of its type: listData, mapData and constrData take it as it is, and the first read of its items refuses it.
    [Fact]
    public void ItemsThatAreNotDataAreRefused()
    {
        VConstant items = new(new ListConstant(ConstantType.PlutusData, [new IntegerConstant(1)]));
        UplcDataList list = Assert.IsType<UplcDataList>(BuiltinHelpers.UnwrapData(DataBuiltins.ListData([items])));
        UplcDataMap map = Assert.IsType<UplcDataMap>(BuiltinHelpers.UnwrapData(DataBuiltins.MapData([new VConstant(new ListConstant(PairOfData.ConstantType, [new IntegerConstant(1)]))])));
        UplcDataConstr constr = Assert.IsType<UplcDataConstr>(BuiltinHelpers.UnwrapData(DataBuiltins.ConstrData([new VConstant(new IntegerConstant(0)), items])));
        Refused(() => list.Values);
        Refused(() => map.Entries);
        Refused(() => constr.Fields);

        static void Refused(Func<object?> read) => Assert.Equal("expected data, got IntegerConstant", Assert.Throws<EvaluationException>(read).Message);
    }

    // equalsData is charged for its smaller side (CostStream.hs:110-123, minCostStream), so neither its walk nor its count of the other side may leave an array behind.
    [Theory]
    [InlineData("9f000102ff")]
    [InlineData("a2010203a0")]
    [InlineData("d8799f000102ff")]
    public void ComparingWithASmallerValueKeepsNothing(string cbor)
    {
        UplcData read = UplcData.FromCbor(Convert.FromHexString(cbor));
        ListConstant list = Unwrap(read);
        UplcData large = Wrap(read, list.Drop(1).Cons(list.Head));
        Term<DeBruijn> term = new ApplyTerm<DeBruijn>(new ApplyTerm<DeBruijn>(new BuiltinTerm<DeBruijn>(DefaultFunction.EqualsData), Con(Wrap(read, list.Drop(1)))), Con(large));
        Assert.Equal(new VConstant(BoolConstant.False), new CekMachine().RunValue(term));
        Assert.False(large switch
        {
            UplcDataConstr constr => constr.InOneArray == constr.InOneArray,
            UplcDataMap map => map.InOneArray == map.InOneArray,
            UplcDataList data => data.InOneArray == data.InOneArray,
            _ => true
        });
    }

    // A script that keeps what each of its 200 turns makes, under the network's maximum units: with a copy in one of the builtins,
    // 10,000 items take 16 MB and more; the node takes the same few objects a turn for any length.
    [Theory]
    [InlineData("[(builtin unListData) d]", false)]
    [InlineData("[(builtin listData) [(force (builtin mkCons)) d [(builtin unListData) d]]]", false)]
    [InlineData("[(builtin unConstrData) [(builtin constrData) k [(builtin unListData) d]]]", false)]
    [InlineData("(case [(builtin constrData) (con integer 0) [(builtin unListData) d]] (lam l l))", false)]
    [InlineData("[(builtin mapData) [(force (builtin mkCons)) [(builtin mkPairData) d d] [(builtin unMapData) d]]]", true)]
    public void ALoopThatKeepsItsListsTakesNoMoreForALongerList(string kept, bool map)
    {
        Assert.Equal(Allocated(1), Allocated(10_000));

        long Allocated(int length)
        {
            UplcData data = map ? new UplcDataMap([.. Enumerable.Repeat((One, One), length)]) : new UplcDataList([.. Enumerable.Repeat(One, length)]);
            Term<DeBruijn> loop = UplcParser.ParseToDeBruijn($"""
                (program 1.1.0 (lam d [(lam s [s s (con integer 200) (constr 0)]) (lam s (lam k (lam acc
                  (force [(force (builtin ifThenElse)) [(builtin equalsInteger) k (con integer 0)] (delay acc)
                    (delay [s s [(builtin subtractInteger) k (con integer 1)] (constr 0 {kept} acc)])]))))]))
                """).Term;
            Term<DeBruijn> term = new ApplyTerm<DeBruijn>(loop, Con(data));
            bool finished = false;
            void Run() => finished = new CekMachine(new ExBudget(10_000_000_000, 14_000_000)).TryRunValue(term, out _);
            return AllocationAssert.Measure(Run, Run, () => Assert.True(finished));
        }
    }

    private static readonly UplcData One = new UplcDataInteger(1);

    private static readonly PairConstant PairOfData = new(ConstantType.PlutusData, ConstantType.PlutusData, new DataConstant(One), new DataConstant(One));

    private static ConstTerm<DeBruijn> Con(UplcData data) => new(new DataConstant(data));

    private static ListConstant Unwrap(UplcData data)
    {
        CekValue[] args = [new VConstant(new DataConstant(data))];
        return data switch
        {
            UplcDataList => BuiltinHelpers.UnwrapListConstant(DataBuiltins.UnListData(args)),
            UplcDataMap => BuiltinHelpers.UnwrapListConstant(DataBuiltins.UnMapData(args)),
            _ => Assert.IsType<ListConstant>(Assert.IsType<PairConstant>(BuiltinHelpers.UnwrapConstant(DataBuiltins.UnConstrData(args))).Second)
        };
    }

    // The data of the same kind as like that holds list, a constructor with tag 0.
    private static UplcData Wrap(UplcData like, ListConstant list)
    {
        VConstant items = new(list);
        return BuiltinHelpers.UnwrapData(like switch
        {
            UplcDataList => DataBuiltins.ListData([items]),
            UplcDataMap => DataBuiltins.MapData([items]),
            _ => DataBuiltins.ConstrData([new VConstant(new IntegerConstant(0)), items])
        });
    }
}
