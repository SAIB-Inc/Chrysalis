using System.Reflection;
using System.Runtime.CompilerServices;
using Chrysalis.Codec.Serialization;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    private const string UInt16FieldDecl = """
        [CborSerializable, CborList]
        public partial record UInt16Box([CborOrder(0)] ushort Value) : CborRecord;
        """;

    private static void AssertRoundTrips(Type type, string hex, object? value)
    {
        byte[] wire = Convert.FromHexString(hex);
        (object model, int consumed) = ReadBox(type, wire);
        Assert.Equal(wire.Length, consumed);
        Assert.Equal(value, type.GetProperty("Value")!.GetValue(model));
        object created = type.GetMethod("Create")!.Invoke(null, [value])!;
        Assert.Equal(wire, SerializeICbor(type, created));
    }

    private static CborDecodeException AssertReadDecodeError(Type type, string hex)
    {
        TargetInvocationException failure = Assert.Throws<TargetInvocationException>(() => ReadBox(type, Convert.FromHexString(hex)));
        return Assert.IsType<CborDecodeException>(failure.InnerException);
    }

    private static void AssertAbove65535(CborDecodeException error, int offset)
    {
        Assert.Equal("unsigned integer at most 65535", error.Expected);
        Assert.Equal("70000", error.Actual);
        Assert.Equal(offset, error.Offset);
        Assert.EndsWith(": expected unsigned integer at most 65535; actual 70000.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UInt16FieldRoundTripsZeroAndMax()
    {
        Type box = CompileCollectionProbe("UInt16FieldProbe", UInt16FieldDecl)
            .GetType("UInt16FieldProbe.UInt16Box", throwOnError: true)!;

        AssertRoundTrips(box, "8100", (ushort)0);
        AssertRoundTrips(box, "8119FFFF", ushort.MaxValue);
    }

    [Fact]
    public void NullableUInt16FieldRoundTrips()
    {
        Type box = CompileCollectionProbe("NullableUInt16Probe", """
            [CborSerializable, CborList]
            public partial record NullableUInt16Box([CborOrder(0), CborNullable] ushort? Value) : CborRecord;
            """).GetType("NullableUInt16Probe.NullableUInt16Box", throwOnError: true)!;

        AssertRoundTrips(box, "81F6", null);
        AssertRoundTrips(box, "8100", (ushort)0);
        AssertRoundTrips(box, "8119FFFF", ushort.MaxValue);
    }

    [Fact]
    public void UInt16FieldAbove65535IsRefusedOnDecode()
    {
        Type box = CompileCollectionProbe("UInt16RefusedProbe", UInt16FieldDecl)
            .GetType("UInt16RefusedProbe.UInt16Box", throwOnError: true)!;

        AssertAbove65535(AssertReadDecodeError(box, "811A00011170"), 1);
    }

    [Fact]
    public void UInt16ListRoundTripsAndRefuses()
    {
        Type box = CompileCollectionProbe("UInt16ListProbe", """
            [CborSerializable]
            public readonly partial record struct UInt16ListBox : ICborType
            {
                public partial List<ushort> Value { get; }
            }
            """).GetType("UInt16ListProbe.UInt16ListBox", throwOnError: true)!;

        AssertRoundTrips(box, "820019FFFF", new List<ushort> { 0, ushort.MaxValue });
        AssertAbove65535(AssertGetterDecodeError(box, Convert.FromHexString("811A00011170")), 1);
    }

    [Fact]
    public void UInt16DictionaryRoundTripsAndRefuses()
    {
        Type box = CompileCollectionProbe("UInt16DictionaryProbe", """
            [CborSerializable]
            public readonly partial record struct UInt16DictionaryBox : ICborType
            {
                public partial Dictionary<ushort, ushort> Value { get; }
            }
            """).GetType("UInt16DictionaryProbe.UInt16DictionaryBox", throwOnError: true)!;

        AssertRoundTrips(box, "A10019FFFF", new Dictionary<ushort, ushort> { [0] = ushort.MaxValue });
        AssertAbove65535(AssertGetterDecodeError(box, Convert.FromHexString("A11A0001117000")), 1);
        AssertAbove65535(AssertGetterDecodeError(box, Convert.FromHexString("A1001A00011170")), 2);
    }

    [Fact]
    public void UInt16PartialPropertyRoundTripsAndRefuses()
    {
        Type box = CompileCollectionProbe("UInt16PropertyProbe", """
            [CborSerializable]
            public readonly partial record struct UInt16PropertyBox : ICborType
            {
                public partial ushort Value { get; }
            }
            """).GetType("UInt16PropertyProbe.UInt16PropertyBox", throwOnError: true)!;

        AssertRoundTrips(box, "00", (ushort)0);
        AssertRoundTrips(box, "19FFFF", ushort.MaxValue);
        CborDecodeException above = AssertGetterDecodeError(box, Convert.FromHexString("1A00011170"));
        AssertAbove65535(above, 0);
        Assert.Contains(".System.UInt16 at byte ", above.Message, StringComparison.Ordinal);
        Assert.Equal("unsigned integer", AssertReadDecodeError(box, "20").Expected);
    }

    [Fact]
    public void UInt16UnionCaseIsProbedAsUnsigned()
    {
        Assembly assembly = CompileCollectionProbe("UInt16UnionProbe", """
            using System.Runtime.CompilerServices;

            [CborSerializable]
            public readonly partial record struct Box<T> : ICborType { public partial T Value { get; } }

            [CborSerializable, CborUnion]
            public readonly partial union SignedOrUnsigned16(Box<int>, Box<ushort>) : ICborType;
            """, "CHCB002");
        Type union = assembly.GetType("UInt16UnionProbe.SignedOrUnsigned16", throwOnError: true)!;
        Type unsignedCase = assembly.GetType("UInt16UnionProbe.Box`1", throwOnError: true)!.MakeGenericType(typeof(ushort));

        Assert.Equal(unsignedCase, PickedCase(union, "00"));
        Assert.Equal(unsignedCase, PickedCase(union, "19FFFF"));
    }

    [Fact]
    public void UInt16FieldShapeTellsUnionCasesApart()
    {
        Assembly assembly = CompileCollectionProbe("UInt16ShapeProbe", """
            using System.Runtime.CompilerServices;

            [CborSerializable, CborList]
            public partial record NumberCase([CborOrder(0)] ushort Value) : CborRecord;

            [CborSerializable, CborList]
            public partial record TextCase([CborOrder(0)] string Value) : CborRecord;

            [CborSerializable, CborUnion]
            public readonly partial union NumberOrText(NumberCase, TextCase) : ICborType;
            """);
        Type union = assembly.GetType("UInt16ShapeProbe.NumberOrText", throwOnError: true)!;
        Type numberCase = assembly.GetType("UInt16ShapeProbe.NumberCase", throwOnError: true)!;
        Type textCase = assembly.GetType("UInt16ShapeProbe.TextCase", throwOnError: true)!;

        Assert.Equal(numberCase, PickedCase(union, "8100"));
        Assert.Equal(numberCase, PickedCase(union, "8119FFFF"));
        Assert.Equal(textCase, PickedCase(union, "816161"));
        AssertAbove65535(AssertReadDecodeError(union, "811A00011170"), 1);
    }

    [Fact]
    public void UInt16GenericArgumentRoundTripsAndRefuses()
    {
        Type box = CompileCollectionProbe("UInt16GenericProbe", """
            [CborSerializable]
            public readonly partial record struct Box<T> : ICborType { public partial T Value { get; } }
            """).GetType("UInt16GenericProbe.Box`1", throwOnError: true)!.MakeGenericType(typeof(ushort));

        AssertRoundTrips(box, "00", (ushort)0);
        AssertRoundTrips(box, "19FFFF", ushort.MaxValue);
        CborDecodeException above = AssertGetterDecodeError(box, Convert.FromHexString("1A00011170"));
        AssertAbove65535(above, 0);
        Assert.Contains(".System.UInt16 at byte ", above.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UInt16IsAGenericPrimitive() =>
        Assert.Equal(ushort.MaxValue, GenericSerializationUtil.Read<ushort>(Convert.FromHexString("19FFFF")));

    private static Type PickedCase(Type union, string hex) =>
        ((IUnion)ReadBox(union, Convert.FromHexString(hex)).Model).Value!.GetType();
}
