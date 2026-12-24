using System.Reflection;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A [CborMap] type with no members builds, and reads and writes the empty map, where the generator used to fail for the whole
    // compilation; a map keyed by integers and one keyed by strings keep their keys.
    [Fact]
    public void EmptyMapReadsAndWritesTheEmptyMap()
    {
        Assembly assembly = CompileCollectionProbe("EmptyMapProbe", """
            [CborSerializable, CborMap]
            public partial record Empty() : CborRecord;
            [CborSerializable, CborMap]
            public readonly partial record struct EmptySliced : ICborType;
            [CborSerializable, CborMap]
            public partial record Numbered([CborProperty(1)] long Amount) : CborRecord;
            [CborSerializable, CborMap]
            public partial record Named([CborProperty("a")] long Amount) : CborRecord;
            """);

        Type empty = assembly.GetType("EmptyMapProbe.Empty", throwOnError: true)!;
        Assert.Equal("A0", WriteBox(empty, Activator.CreateInstance(empty)!));
        Assert.Equal("A0", WriteBox(empty, empty.GetMethod("Create")!.Invoke(null, [])!));
        Assert.Equal(1, ReadBox(empty, Convert.FromHexString("A0")).Consumed);

        Type sliced = assembly.GetType("EmptyMapProbe.EmptySliced", throwOnError: true)!;
        Assert.Equal("A0", WriteBox(sliced, sliced.GetMethod("Create")!.Invoke(null, [])!));
        Assert.Equal(1, ReadBox(sliced, Convert.FromHexString("A0")).Consumed);

        Type numbered = assembly.GetType("EmptyMapProbe.Numbered", throwOnError: true)!;
        Assert.Equal("A10105", WriteBox(numbered, Activator.CreateInstance(numbered, 5L)!));
        Type named = assembly.GetType("EmptyMapProbe.Named", throwOnError: true)!;
        Assert.Equal("A1616105", WriteBox(named, Activator.CreateInstance(named, 5L)!));
    }
}
