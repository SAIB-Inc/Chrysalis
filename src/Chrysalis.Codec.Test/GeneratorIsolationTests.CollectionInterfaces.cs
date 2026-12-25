using System.Buffers;
using System.Reflection;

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

    // An array is major type 4: its count in the head, or the indefinite head 9F and its items up to the break FF (RFC 8949, sections 3.1 and 3.2.2).
    // A member declared T[] or HashSet<T> reads both, and a record made from what it read writes the same form back; a view writes the bytes it read.
    [Fact]
    public void ArrayAndSetMembersReadAndWriteBothArrayForms()
    {
        Assembly assembly = CompileCollectionProbe("ArrayAndSetProbe", """
            [CborSerializable, CborList]
            public partial record ArrayBox([CborOrder(0)] ulong[] Items) : CborRecord;
            [CborSerializable, CborList]
            public partial record SetBox([CborOrder(0)] HashSet<ulong> Items) : CborRecord;
            // Items of byte[]: an empty array spelled new T[0] would read new byte[][0] and not compile.
            [CborSerializable, CborList]
            public partial record BytesBox([CborOrder(0)] byte[][] Items) : CborRecord;
            [CborSerializable]
            public readonly partial record struct ArrayView : ICborType
            {
                public partial ulong[] Items { get; }
            }
            [CborSerializable]
            public readonly partial record struct SetView : ICborType
            {
                public partial HashSet<ulong> Items { get; }
            }
            """);
        foreach (string array in new[] { "83010203", "9F010203FF" })
        {
            foreach ((string name, string wire) in new[] { ("ArrayBox", "81" + array), ("SetBox", "81" + array), ("ArrayView", array), ("SetView", array) })
            {
                Type type = assembly.GetType("ArrayAndSetProbe." + name, throwOnError: true)!;
                (object read, int consumed) = ReadBox(type, Convert.FromHexString(wire));
                Assert.Equal(wire.Length / 2, consumed);
                object items = type.GetProperty("Items")!.GetValue(read)!;
                Assert.Equal([1UL, 2UL, 3UL], [.. Assert.IsAssignableFrom<IEnumerable<ulong>>(items)]);
                Assert.Equal(wire, WriteBox(type, type.IsValueType ? read : Activator.CreateInstance(type, items)!));
            }
        }

        // An empty array is 80 (RFC 8949, section 3.1). One read as 9F FF writes 9F FF back, and the empty array that List<T>.ToArray shares still writes 80.
        Type box = assembly.GetType("ArrayAndSetProbe.ArrayBox", throwOnError: true)!;
        (object indefinite, _) = ReadBox(box, Convert.FromHexString("819FFF"));
        Assert.Equal("819FFF", WriteBox(box, Activator.CreateInstance(box, box.GetProperty("Items")!.GetValue(indefinite))!));
        Assert.Equal("8180", WriteBox(box, Activator.CreateInstance(box, new List<ulong>().ToArray())!));
    }
}
