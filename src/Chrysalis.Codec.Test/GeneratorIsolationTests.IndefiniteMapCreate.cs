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

    // A [CborMap, CborDefinite] value read from an indefinite map and then changed is written as the definite map the attribute asks for.
    [Fact]
    public void DefiniteMapIsWrittenDefiniteAfterAnIndefiniteRead()
    {
        Type fee = CompileCollectionProbe("DefiniteMapProbe", """
            [CborSerializable, CborMap, CborDefinite]
            public partial record Fee([CborProperty(0)] long Amount) : CborRecord;
            """).GetType("DefiniteMapProbe.Fee", throwOnError: true)!;
        object model = ReadBox(fee, Convert.FromHexString("BF0005FF")).Model;
        fee.GetProperty("Amount")!.SetValue(model, 6L);
        Assert.Equal("A10006", WriteBox(fee, model));
    }
}
