using System.Reflection;
using Chrysalis.Codec.Serialization;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // [CborDefinite] on a list or map member wins over the indefinite form its collection was read in elsewhere:
    // Write gives the definite headers the member's own reader takes, so Create reads back what it wrote.
    [Fact]
    public void DefiniteMemberWinsOverTrackedIndefinite()
    {
        Assembly assembly = CompileCollectionProbe("DefiniteMemberProbe", """
            [CborSerializable, CborList]
            public partial record Fixed([CborOrder(0), CborDefinite] List<long> Items, [CborOrder(1), CborDefinite] Dictionary<long, long> Pairs) : CborRecord;
            """);
        const string Wire = "82820102A10005";
        List<long> items = [1, 2];
        Dictionary<long, long> pairs = new() { [0] = 5 };
        IndefiniteStateTracker.SetIndefinite(items);
        IndefiniteStateTracker.SetIndefinite(pairs);

        Type type = assembly.GetType("DefiniteMemberProbe.Fixed", throwOnError: true)!;
        Assert.Equal(Wire, WriteBox(type, Activator.CreateInstance(type, items, pairs)!));
        Assert.Equal(Wire, WriteBox(type, type.GetMethod("Create")!.Invoke(null, [items, pairs])!));
    }

    // A member that holds both marks, its own and its class's, is read as indefinite, so Write and Create give it indefinite
    // and Read takes what they give, whichever of the two the class carries.
    [Fact]
    public void MemberOfBothMarksIsWrittenAsItIsRead()
    {
        Assembly assembly = CompileCollectionProbe("BothMarksMemberProbe", $$"""
            {{ConstructorNamesStorage}}
            [CborSerializable, CborList, CborDefinite]
            public partial class Open : Storage
            {
                [CborOrder(0), CborIndefinite] public List<long> Items { get; }
                public Open(List<long> items) => Items = items;
            }
            [CborSerializable, CborList, CborIndefinite]
            public partial class Fixed : Storage
            {
                [CborOrder(0), CborDefinite] public List<long> Items { get; }
                public Fixed(List<long> items) => Items = items;
            }
            """);
        foreach ((string name, string wire) in new[] { ("Open", "819F0102FF"), ("Fixed", "9F9F0102FFFF") })
        {
            Type type = assembly.GetType("BothMarksMemberProbe." + name, throwOnError: true)!;
            List<long> items = [1, 2];
            foreach (object model in new[] { Activator.CreateInstance(type, items)!, type.GetMethod("Create")!.Invoke(null, [items])! })
            {
                Assert.Equal(wire, WriteBox(type, model));
                (object read, int consumed) = ReadBox(type, Convert.FromHexString(wire));
                Assert.Equal(wire.Length / 2, consumed);
                Assert.Equal([1L, 2L], Assert.IsType<List<long>>(type.GetProperty("Items")!.GetValue(read)));
            }
        }
    }
}
