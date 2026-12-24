using System.Reflection;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A one-member type writes null for a member that is null, whether the member is [CborNullable] or only has `?`. The record's
    // reader and the record struct's reader and getter read that null back, so Create(null) and a round trip through the bytes give
    // null, for a member of each shape, and a value that is not null is written as it was. A null behind a tag is no null: the record
    // struct's reader refuses it for a text or bytes member. A list that holds such a type keeps the null in its place.
    [Fact]
    public void OneMemberTypeReadsTheNullItWrites()
    {
        Assembly assembly = CompileCollectionProbe("OneMemberNullProbe", """
            [CborSerializable] public partial record TextBox([CborNullable] string Value) : CborRecord;
            [CborSerializable] public partial record NumberBox([CborNullable] long? Value) : CborRecord;
            [CborSerializable] public partial record BytesBox([CborNullable] byte[] Value) : CborRecord;
            [CborSerializable] public partial record ListBox([CborNullable] List<int> Value) : CborRecord;
            [CborSerializable] public partial record MapBox([CborNullable] Dictionary<int, int> Value) : CborRecord;
            [CborSerializable] public readonly partial record struct TextSlot : ICborType { [CborNullable] public partial string Value { get; } }
            [CborSerializable] public readonly partial record struct NumberSlot : ICborType { [CborNullable] public partial long? Value { get; } }
            [CborSerializable] public readonly partial record struct BytesSlot : ICborType { [CborNullable] public partial byte[] Value { get; } }
            [CborSerializable] public readonly partial record struct ListSlot : ICborType { [CborNullable] public partial List<int> Value { get; } }
            [CborSerializable] public readonly partial record struct MapSlot : ICborType { [CborNullable] public partial Dictionary<int, int> Value { get; } }
            [CborSerializable] public partial record PlainTextBox(string? Value) : CborRecord;
            [CborSerializable] public partial record PlainNumberBox(long? Value) : CborRecord;
            [CborSerializable] public partial record PlainBytesBox(byte[]? Value) : CborRecord;
            [CborSerializable] public partial record PlainListBox(List<int>? Value) : CborRecord;
            [CborSerializable] public partial record PlainMapBox(Dictionary<int, int>? Value) : CborRecord;
            [CborSerializable] public readonly partial record struct PlainTextSlot : ICborType { public partial string? Value { get; } }
            [CborSerializable] public readonly partial record struct PlainNumberSlot : ICborType { public partial long? Value { get; } }
            [CborSerializable] public readonly partial record struct PlainBytesSlot : ICborType { public partial byte[]? Value { get; } }
            [CborSerializable] public readonly partial record struct PlainListSlot : ICborType { public partial List<int>? Value { get; } }
            [CborSerializable] public readonly partial record struct PlainMapSlot : ICborType { public partial Dictionary<int, int>? Value { get; } }
            [CborSerializable, CborList] public partial record Letter([CborOrder(0)] PlainNumberBox Memo, [CborOrder(1)] long Amount) : CborRecord;
            """);
        foreach ((string shape, object value, string wire) in new (string, object, string)[]
        {
            ("Text", "a", "6161"),
            ("Number", 5L, "05"),
            ("Bytes", new byte[] { 1 }, "4101"),
            ("List", new List<int> { 1 }, "8101"),
            ("Map", new Dictionary<int, int> { [1] = 2 }, "A10102"),
        })
        {
            foreach (string mark in new[] { "", "Plain" })
            {
                Type boxed = assembly.GetType($"OneMemberNullProbe.{mark}{shape}Box", throwOnError: true)!;
                Assert.Equal("F6", WriteBox(boxed, Activator.CreateInstance(boxed, [null])!));
                foreach (Type type in new[] { boxed, assembly.GetType($"OneMemberNullProbe.{mark}{shape}Slot", throwOnError: true)! })
                {
                    object created = type.GetMethod("Create")!.Invoke(null, [null])!;
                    Assert.Equal("F6", WriteBox(type, created));
                    Assert.Null(type.GetProperty("Value")!.GetValue(created));
                    (object read, int consumed) = ReadBox(type, Convert.FromHexString("F6"));
                    Assert.Equal(1, consumed);
                    Assert.Null(type.GetProperty("Value")!.GetValue(read));
                    Assert.Equal("F6", WriteBox(type, read));
                    if (type != boxed && shape is "Text" or "Bytes") { _ = Assert.Throws<TargetInvocationException>(() => ReadBox(type, Convert.FromHexString("C6F6"))); }
                    Assert.Equal(wire, WriteBox(type, type.GetMethod("Create")!.Invoke(null, [value])!));
                }
            }
        }

        Type letter = assembly.GetType("OneMemberNullProbe.Letter", throwOnError: true)!;
        Type memo = assembly.GetType("OneMemberNullProbe.PlainNumberBox", throwOnError: true)!;
        Assert.Equal("82F605", WriteBox(letter, Activator.CreateInstance(letter, [Activator.CreateInstance(memo, [null]), 5L])!));
        (object letterRead, int letterConsumed) = ReadBox(letter, Convert.FromHexString("82F605"));
        Assert.Equal(3, letterConsumed);
        Assert.Null(memo.GetProperty("Value")!.GetValue(letter.GetProperty("Memo")!.GetValue(letterRead)));
        Assert.Equal(5L, letter.GetProperty("Amount")!.GetValue(letterRead));
    }

    // A list case of a union with a [CborNullable] member without `?` is chosen for the null that member writes, and gives it back,
    // whether the member is a text or a list of its own. Any other list still goes to the case whose member holds it.
    [Fact]
    public void UnionChoosesTheListCaseWhoseMemberTakesNull()
    {
        Assembly assembly = CompileCollectionProbe("NullCaseProbe", """
            [CborSerializable, CborUnion] public partial interface IChoice : ICborType;
            [CborSerializable, CborList] public partial record Named([CborOrder(0), CborNullable] string Name) : CborRecord, IChoice;
            [CborSerializable, CborList] public partial record Counted([CborOrder(0)] long Count) : CborRecord, IChoice;
            [CborSerializable, CborList] public partial record Inner([CborOrder(0)] long Value) : CborRecord;
            [CborSerializable, CborUnion] public partial interface IHeld : ICborType;
            [CborSerializable, CborList] public partial record Held([CborOrder(0), CborNullable] Inner Item) : CborRecord, IHeld;
            [CborSerializable, CborList] public partial record Bare([CborOrder(0)] string Text) : CborRecord, IHeld;
            [CborSerializable, CborList] public partial record Pair([CborOrder(0)] long A, [CborOrder(1)] long B) : CborRecord;
            [CborSerializable, CborList] public partial record Other([CborOrder(0)] Pair Item) : CborRecord, IHeld;
            """);
        foreach ((string union, string chosen, string member, string other, string otherWire) in new[]
        {
            ("IChoice", "Named", "Name", "Counted", "8105"),
            ("IHeld", "Held", "Item", "Bare", "816161"),
            ("IHeld", "Held", "Item", "Other", "81820102"),
        })
        {
            Type type = assembly.GetType($"NullCaseProbe.{union}", throwOnError: true)!;
            Type nullCase = assembly.GetType($"NullCaseProbe.{chosen}", throwOnError: true)!;
            Assert.Equal("81F6", WriteBox(nullCase, nullCase.GetMethod("Create")!.Invoke(null, [null])!));

            (object read, int consumed) = ReadBox(type, Convert.FromHexString("81F6"));
            Assert.Equal(2, consumed);
            Assert.Equal(nullCase, read.GetType());
            Assert.Null(nullCase.GetProperty(member)!.GetValue(read));
            Assert.Equal(assembly.GetType($"NullCaseProbe.{other}", throwOnError: true)!, ReadBox(type, Convert.FromHexString(otherWire)).Model.GetType());
        }
    }
}
