using System.Reflection;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A member named Item beside a list member and one named Kvp beside a map member: Create keeps their parameter
    // names item and kvp, and the loop locals of the generated writers take names no member can have, so the type
    // builds clean and Create writes what Write writes.
    [Fact]
    public void ItemAndKvpMembersBuildBesideAListAndAMap()
    {
        Assembly assembly = CompileCollectionProbe("WriterLocalsProbe", """
            [CborSerializable, CborList]
            public partial record Box([CborOrder(0)] int Item, [CborOrder(1)] List<int> Values, [CborOrder(2)] int Kvp, [CborOrder(3)] Dictionary<int, int> Pairs) : CborRecord;
            """);
        const string Wire = "840182020304A10506";
        List<int> values = [2, 3];
        Dictionary<int, int> pairs = new() { [5] = 6 };

        Type type = assembly.GetType("WriterLocalsProbe.Box", throwOnError: true)!;
        MethodInfo create = type.GetMethod("Create")!;
        Assert.Equal("item,values,kvp,pairs", string.Join(",", create.GetParameters().Select(static parameter => parameter.Name)));
        Assert.Equal(Wire, WriteBox(type, Activator.CreateInstance(type, 1, values, 4, pairs)!));
        Assert.Equal(Wire, WriteBox(type, create.Invoke(null, [1, values, 4, pairs])!));
    }
}
