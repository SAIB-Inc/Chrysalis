using System.Reflection;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A [CborNullable] member without the C# `?` is written as null when it is empty or null. The map reader and the record struct's
    // getters read that null back, as the list reader does, so Read and Create take the bytes Write wrote.
    [Fact]
    public void NullableMemberWithoutMarkReadsTheNullItWrites()
    {
        Assembly assembly = CompileCollectionProbe("NullableMarkProbe", """
            [CborSerializable, CborMap]
            public partial record Keyed([CborProperty(0), CborNullable] ReadOnlyMemory<byte> Data, [CborProperty(1), CborNullable] string Text) : CborRecord;
            [CborSerializable, CborMap]
            public readonly partial record struct Sliced : ICborType
            {
                [CborProperty(0), CborNullable] public partial ReadOnlyMemory<byte> Data { get; }
                [CborProperty(1), CborNullable] public partial string Text { get; }
            }
            """);
        const string Wire = "A200F601F6";

        Type keyed = assembly.GetType("NullableMarkProbe.Keyed", throwOnError: true)!;
        Assert.Equal(Wire, WriteBox(keyed, Activator.CreateInstance(keyed, ReadOnlyMemory<byte>.Empty, null)!));
        (object read, int consumed) = ReadBox(keyed, Convert.FromHexString(Wire));
        Assert.Equal(5, consumed);
        AssertNullMembers(keyed, read);
        AssertNullMembers(keyed, keyed.GetMethod("Create")!.Invoke(null, [ReadOnlyMemory<byte>.Empty, null])!);

        Type sliced = assembly.GetType("NullableMarkProbe.Sliced", throwOnError: true)!;
        object created = sliced.GetMethod("Create")!.Invoke(null, [ReadOnlyMemory<byte>.Empty, null])!;
        Assert.Equal(Wire, WriteBox(sliced, created));
        AssertNullMembers(sliced, created);
        AssertNullMembers(sliced, ReadBox(sliced, Convert.FromHexString(Wire)).Model);

        static void AssertNullMembers(Type type, object model)
        {
            Assert.True(((ReadOnlyMemory<byte>)type.GetProperty("Data")!.GetValue(model)!).IsEmpty);
            Assert.Null(type.GetProperty("Text")!.GetValue(model));
        }
    }

    // The getter of a record struct member of each shape that is [CborNullable] without `?` (a codec type, a union-hinted member, a type parameter, a list, a dictionary, a CborAny)
    // reads the null Create writes; each shape that still refuses it is named.
    [Fact]
    public void NullableGetterOfEveryMemberShapeReadsTheNullItWrites()
    {
        Assembly assembly = CompileCollectionProbe("NullableShapeProbe", """
            [CborSerializable, CborList]
            public partial record Inner([CborOrder(0)] int Value) : CborRecord;
            [CborSerializable, CborMap]
            public readonly partial record struct Shapes : ICborType
            {
                [CborProperty(0), CborNullable] public partial Inner Node { get; }
                [CborProperty(1), CborNullable] public partial List<int> Numbers { get; }
                [CborProperty(2), CborNullable] public partial Dictionary<int, int> Pairs { get; }
                [CborProperty(3), CborNullable] public partial CborAny Free { get; }
            }
            [CborSerializable, CborMap]
            public readonly partial record struct Open<T> : ICborType
            {
                [CborProperty(0), CborNullable] public partial T Item { get; }
            }
            [CborSerializable, CborList]
            public readonly partial record struct Hinted : ICborType
            {
                [CborOrder(0)] public partial int Kind { get; }
                [CborOrder(1), CborNullable, CborUnionHint(nameof(Kind), 0, typeof(Number))] public partial IValue Item { get; }
            }
            [CborSerializable, CborUnion] public partial interface IValue : ICborType;
            [CborSerializable] public readonly partial record struct Number : IValue { public partial int Item { get; } }
            """);

        Type shapes = assembly.GetType("NullableShapeProbe.Shapes", throwOnError: true)!;
        Type open = assembly.GetType("NullableShapeProbe.Open`1", throwOnError: true)!.MakeGenericType(assembly.GetType("NullableShapeProbe.Inner", throwOnError: true)!);
        Type hinted = assembly.GetType("NullableShapeProbe.Hinted", throwOnError: true)!;
        string[] refusals =
        [
            Refusal(shapes, [null, null, null, null], "A400F601F602F603F6", "Node", "Numbers", "Pairs", "Free"),
            Refusal(open, [null], "A100F6", "Item"),
            Refusal(hinted, [0, null], "8200F6", "Item"),
        ];
        Assert.Equal(string.Empty, string.Concat(refusals));

        static string Refusal(Type type, object?[] arguments, string wire, params string[] names)
        {
            Assert.Equal(wire, WriteBox(type, type.GetMethod("Create")!.Invoke(null, arguments)!));
            object model = ReadBox(type, Convert.FromHexString(wire)).Model;
            return string.Concat(names.Select(name =>
            {
                try
                {
                    return type.GetProperty(name)!.GetValue(model) is null ? string.Empty : $"{type.Name}.{name} reads a value; ";
                }
                catch (TargetInvocationException error)
                {
                    return $"{type.Name}.{name} throws {error.InnerException!.GetType().Name}; ";
                }
            }));
        }
    }

    // A type parameter closed over a value type reads the null Write writes as its default: the cast of a boxed null to the value type would throw.
    [Fact]
    public void NullableTypeParameterMemberClosedOverAValueTypeReadsTheNullAsDefault()
    {
        Assembly assembly = CompileCollectionProbe("NullableTypeParameterProbe", """
            [CborSerializable, CborMap]
            public partial record Keyed<T>([CborProperty(0), CborNullable] T Item) : CborRecord;
            """);
        Type keyed = assembly.GetType("NullableTypeParameterProbe.Keyed`1", throwOnError: true)!.MakeGenericType(typeof(long));

        (object read, int consumed) = ReadBox(keyed, Convert.FromHexString("A100F6"));

        Assert.Equal(3, consumed);
        Assert.Equal(0L, (long)keyed.GetProperty("Item")!.GetValue(read)!);
    }

    // An indefinite list reads the null of a [CborNullable] member without `?` and refuses the member's absence, as a definite list does.
    [Fact]
    public void IndefiniteListRefusesAMissingNullableMemberWithoutMark()
    {
        Type pair = CompileCollectionProbe("NullableTailProbe", """
            [CborSerializable, CborList]
            public partial record Pair([CborOrder(0)] long Number, [CborOrder(1), CborNullable] string Text) : CborRecord;
            """).GetType("NullableTailProbe.Pair", throwOnError: true)!;

        Assert.Null(pair.GetProperty("Text")!.GetValue(ReadBox(pair, Convert.FromHexString("9F01F6FF")).Model));
        Assert.Equal("NullableTailProbe.Pair", AssertReadDecodeError(pair, "8101").TypePath);
        Assert.Equal("NullableTailProbe.Pair.Text", AssertReadDecodeError(pair, "9F01FF").TypePath);
    }
}
