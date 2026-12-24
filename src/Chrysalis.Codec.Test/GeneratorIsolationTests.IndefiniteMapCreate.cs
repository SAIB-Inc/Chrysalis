using System.Reflection;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // Create of a [CborMap, CborIndefinite] type writes the indefinite map Write writes, so one value has one encoding and one hash.
    [Fact]
    public void IndefiniteMapCreateWritesWhatWriteWrites()
    {
        Assembly assembly = CompileCollectionProbe("IndefiniteMapCreateProbe", """
            [CborSerializable, CborMap, CborIndefinite]
            public partial record Open([CborProperty(0)] long Number) : CborRecord;
            [CborSerializable, CborMap, CborIndefinite]
            public readonly partial record struct OpenSliced : ICborType
            {
                [CborProperty(0)] public partial long Number { get; }
            }
            """);
        const string Wire = "BF0005FF";

        Type open = assembly.GetType("IndefiniteMapCreateProbe.Open", throwOnError: true)!;
        Assert.Equal(Wire, WriteBox(open, Activator.CreateInstance(open, 5L)!));
        Assert.Equal(Wire, WriteBox(open, open.GetMethod("Create")!.Invoke(null, [5L])!));

        Type sliced = assembly.GetType("IndefiniteMapCreateProbe.OpenSliced", throwOnError: true)!;
        Assert.Equal(Wire, WriteBox(sliced, sliced.GetMethod("Create")!.Invoke(null, [5L])!));
    }
}
