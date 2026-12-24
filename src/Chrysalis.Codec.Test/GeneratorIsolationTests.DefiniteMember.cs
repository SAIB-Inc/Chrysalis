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
}
