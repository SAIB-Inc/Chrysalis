using System.Buffers;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    private static string WriteBox(Type type, object model)
    {
        ArrayBufferWriter<byte> output = new();
        _ = type.GetMethod("Write", [typeof(IBufferWriter<byte>), type])!.Invoke(null, [output, model]);
        return Convert.ToHexString(output.WrittenSpan);
    }

    // A class property of a list type is written as the list: the one array of the list alone, inside the array of the class.
    [Fact]
    public void ClassListPropertyIsWrittenAsAList()
    {
        Type type = CompileCollectionProbe("ClassListProbe", """
            public class Storage
            {
                public ReadOnlyMemory<byte> Raw { get; set; }
                public bool IsIndefinite { get; set; }
                public ulong ConstrIndex { get; set; }
            }
            [CborSerializable, CborList]
            public partial class ListBox : Storage
            {
                public List<ulong> Items { get; }
                public ListBox(List<ulong> items) => Items = items;
            }
            """).GetType("ClassListProbe.ListBox", throwOnError: true)!;
        Assert.Equal("8183010203", WriteBox(type, Activator.CreateInstance(type, new List<ulong> { 1, 2, 3 })!));
    }

    // A property of the interface type IDictionary is a map: {1: 2} is read and written as a CBOR map.
    [Fact]
    public void InterfaceDictionaryPropertyRoundTripsAsAMap()
    {
        Type type = CompileCollectionProbe("InterfaceMapProbe", """
            [CborSerializable, CborList]
            public partial record MapBox([CborOrder(0)] IDictionary<int, int> Entries) : CborRecord;
            """).GetType("InterfaceMapProbe.MapBox", throwOnError: true)!;
        (object model, int consumed) = ReadBox(type, Convert.FromHexString("81A10102"));
        Assert.Equal(4, consumed);
        IDictionary<int, int> entries = Assert.IsAssignableFrom<IDictionary<int, int>>(type.GetProperty("Entries")!.GetValue(model));
        Assert.Equal(KeyValuePair.Create(1, 2), Assert.Single(entries));
        Assert.Equal("81A10102", WriteBox(type, model));
    }
}
