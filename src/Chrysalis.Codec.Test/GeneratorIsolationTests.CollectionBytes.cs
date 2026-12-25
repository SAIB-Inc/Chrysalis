using System.Reflection;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    private static readonly string[] EncodedListPrefixes = ["83", "9F"];
    private static readonly string[] EncodedMapPrefixes = ["A2", "BF"];
    private const string EncodedListDecl = """
        [CborSerializable]
        public readonly partial record struct EncodedListBox : ICborType
        {
            public partial List<CborEncodedValue> Value { get; }
        }
        """;

    private static Assembly CompileCollectionProbe(string name, string declarations, string? expectedDiagnostic = null)
    {
        string source = $$"""
            #nullable enable
            global using System;
            global using System.Collections.Generic;
            global using System.Linq;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace {{name}};
            {{declarations}}
            """;
        GeneratorDriver driver = CreateDriver().RunGeneratorsAndUpdateCompilation(
            CreateCompilation(name, source), out Compilation output, out _);
        Assert.DoesNotContain(driver.GetRunResult().Diagnostics, diagnostic => diagnostic.Id != expectedDiagnostic);
        Assert.DoesNotContain(output.GetDiagnostics(), static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        using MemoryStream image = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = output.Emit(image);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return Assembly.Load(image.ToArray());
    }

    private static (object Model, int Consumed) ReadBox(Type type, ReadOnlyMemory<byte> input)
    {
        MethodInfo read = type.GetMethod("Read", [typeof(ReadOnlyMemory<byte>), typeof(int).MakeByRefType()])!;
        object?[] args = [input, 0];
        object model = read.Invoke(null, args)!;
        return (model, (int)args[1]!);
    }

    private static CborDecodeException AssertGetterDecodeError(Type type, byte[] wire)
    {
        (object model, int consumed) = ReadBox(type, wire);
        Assert.Equal(wire.Length, consumed);
        TargetInvocationException failure = Assert.Throws<TargetInvocationException>(() => type.GetProperty("Value")!.GetValue(model));
        return Assert.IsType<CborDecodeException>(failure.InnerException);
    }

    [Fact]
    public void SyntheticEncodedListBorrowsDefiniteEntries()
    {
        Type boxType = CompileCollectionProbe("EncodedListBorrowProbe", EncodedListDecl)
            .GetType("EncodedListBorrowProbe.EncodedListBox", throwOnError: true)!;
        PropertyInfo prop = boxType.GetProperty("Value")!;

        foreach (string open in EncodedListPrefixes)
        {
            string close = open == "9F" ? "FF" : "";
            byte[] wire = Convert.FromHexString(open + "421122" + "D818423344" + "D8185F41AA41BBFF" + close);
            byte[] buf = [0xAA, 0xBB, .. wire, 0xEE];
            ReadOnlyMemory<byte> input = buf.AsMemory(2, wire.Length + 1);

            (object model, int consumed) = ReadBox(boxType, input);
            Assert.Equal(wire.Length, consumed);
            Assert.Equal(0xEE, input.Span[consumed]);
            List<CborEncodedValue> items = (List<CborEncodedValue>)prop.GetValue(model)!;
            Assert.Equal(3, items.Count);
            Assert.True(items[0].Value.Equals(input.Slice(2, 2)));
            Assert.True(items[1].Value.Equals(input.Slice(7, 2)));

            buf.AsSpan().Fill(0x77);
            Assert.Equal(Convert.FromHexString("7777"), items[0].Value.ToArray());
            Assert.Equal(Convert.FromHexString("7777"), items[1].Value.ToArray());
            Assert.Equal(Convert.FromHexString("AABB"), items[2].Value.ToArray());
        }

        // A second tag, and a tag other than 24, are refused.
        CborDecodeException secondTag = AssertGetterDecodeError(boxType, Convert.FromHexString("81D818D818423344"));
        Assert.Equal(("EncodedListBorrowProbe.EncodedListBox.Value.item", 3, "byte string", "semantic tag"), (secondTag.TypePath, secondTag.Offset, secondTag.Expected, secondTag.Actual));
        CborDecodeException otherTag = AssertGetterDecodeError(boxType, Convert.FromHexString("81C1D8185F41AA41BBFF"));
        Assert.Equal(("EncodedListBorrowProbe.EncodedListBox.Value.item", 1, "tag 24", "1"), (otherTag.TypePath, otherTag.Offset, otherTag.Expected, otherTag.Actual));
    }

    [Fact]
    public void SyntheticEncodedListPreservesOwnedChunksAndSlotErrors()
    {
        Type boxType = CompileCollectionProbe("EncodedListControlProbe", EncodedListDecl)
            .GetType("EncodedListControlProbe.EncodedListBox", throwOnError: true)!;
        PropertyInfo prop = boxType.GetProperty("Value")!;

        foreach (string open in EncodedListPrefixes)
        {
            string close = open == "9F" ? "FF" : "";
            byte[] wire = Convert.FromHexString(open + "421122" + "D8185F41AA41BBFF" + "D8185F4041CCFF" + close);
            byte[] buf = [0xAA, 0xBB, .. wire, 0xEE];
            ReadOnlyMemory<byte> input = buf.AsMemory(2, wire.Length + 1);

            (object model, int consumed) = ReadBox(boxType, input);
            Assert.Equal(wire.Length, consumed);
            List<CborEncodedValue> items = (List<CborEncodedValue>)prop.GetValue(model)!;
            buf.AsSpan().Fill(0x77);
            Assert.Equal(Convert.FromHexString("AABB"), items[1].Value.ToArray());
            Assert.Equal(Convert.FromHexString("CC"), items[2].Value.ToArray());
        }

        CborDecodeException otherTag = AssertGetterDecodeError(boxType, Convert.FromHexString("81C1D8185F4041CCFF"));
        Assert.Equal(("EncodedListControlProbe.EncodedListBox.Value.item", 1, "tag 24", "1"), (otherTag.TypePath, otherTag.Offset, otherTag.Expected, otherTag.Actual));

        CborDecodeException thirdTag = AssertGetterDecodeError(boxType, Convert.FromHexString("81D818D818D81841AA"));
        Assert.Equal("EncodedListControlProbe.EncodedListBox.Value.item", thirdTag.TypePath);
        Assert.Equal("byte string", thirdTag.Expected);
        Assert.Equal("semantic tag", thirdTag.Actual);
        Assert.Equal(3, thirdTag.Offset);

        CborDecodeException wrongKind = AssertGetterDecodeError(boxType, Convert.FromHexString("81D8186161"));
        Assert.Equal("EncodedListControlProbe.EncodedListBox.Value.item", wrongKind.TypePath);
        Assert.Equal("text string", wrongKind.Actual);
        Assert.Equal(4, wrongKind.Offset);

        _ = Assert.Throws<TargetInvocationException>(() => ReadBox(boxType, Convert.FromHexString("8142AA")));
    }

    [Fact]
    public void SyntheticEncodedMapsCompileBorrowDefiniteKeepOwnedChunksAndPinSlotErrors()
    {
        Assembly assembly = CompileCollectionProbe("EncodedMapProbe", """
            [CborSerializable]
            public readonly partial record struct EncodedKeyMapBox : ICborType
            {
                public partial Dictionary<CborEncodedValue, int> Value { get; }
            }
            [CborSerializable]
            public readonly partial record struct EncodedValMapBox : ICborType
            {
                public partial Dictionary<int, CborEncodedValue> Value { get; }
            }
            [CborSerializable]
            public readonly partial record struct EncodedBothMapBox : ICborType
            {
                public partial Dictionary<CborEncodedValue, CborEncodedValue> Value { get; }
            }
            """);
        Type keyBox = assembly.GetType("EncodedMapProbe.EncodedKeyMapBox", throwOnError: true)!;
        Type valBox = assembly.GetType("EncodedMapProbe.EncodedValMapBox", throwOnError: true)!;
        Type bothBox = assembly.GetType("EncodedMapProbe.EncodedBothMapBox", throwOnError: true)!;

        foreach (string open in EncodedMapPrefixes)
        {
            string close = open == "BF" ? "FF" : "";

            byte[] kWire = Convert.FromHexString(open + "D818421122" + "01" + "D8185F41AA41BBFF" + "02" + close);
            byte[] kBuf = [0xAA, 0xBB, .. kWire, 0xEE];
            ReadOnlyMemory<byte> kIn = kBuf.AsMemory(2, kWire.Length + 1);
            (object kModel, int kc) = ReadBox(keyBox, kIn);
            Assert.Equal(kWire.Length, kc);
            KeyValuePair<CborEncodedValue, int>[] kEntries = [.. (Dictionary<CborEncodedValue, int>)keyBox.GetProperty("Value")!.GetValue(kModel)!];
            Assert.True(kEntries[0].Key.Value.Equals(kIn.Slice(4, 2)));
            Assert.Equal(1, kEntries[0].Value);
            Assert.Equal(2, kEntries[1].Value);
            kBuf.AsSpan().Fill(0x55);
            Assert.Equal(Convert.FromHexString("5555"), kEntries[0].Key.Value.ToArray());
            Assert.Equal(Convert.FromHexString("AABB"), kEntries[1].Key.Value.ToArray());

            byte[] vWire = Convert.FromHexString(open + "01" + "D818423344" + "02" + "D8185F41CC41DDFF" + close);
            byte[] vBuf = [0xAA, 0xBB, .. vWire, 0xEE];
            ReadOnlyMemory<byte> vIn = vBuf.AsMemory(2, vWire.Length + 1);
            (object vModel, int vc) = ReadBox(valBox, vIn);
            Assert.Equal(vWire.Length, vc);
            Dictionary<int, CborEncodedValue> vMap = (Dictionary<int, CborEncodedValue>)valBox.GetProperty("Value")!.GetValue(vModel)!;
            Assert.True(vMap[1].Value.Equals(vIn.Slice(5, 2)));
            vBuf.AsSpan().Fill(0x66);
            Assert.Equal(Convert.FromHexString("6666"), vMap[1].Value.ToArray());
            Assert.Equal(Convert.FromHexString("CCDD"), vMap[2].Value.ToArray());

            byte[] bWire = Convert.FromHexString(open + "4101" + "D818427788" + "D8185F4102FF" + "5F41EEFF" + close);
            byte[] bBuf = [0xAA, 0xBB, .. bWire, 0xEE];
            ReadOnlyMemory<byte> bIn = bBuf.AsMemory(2, bWire.Length + 1);
            (object bModel, int bc) = ReadBox(bothBox, bIn);
            Assert.Equal(bWire.Length, bc);
            KeyValuePair<CborEncodedValue, CborEncodedValue>[] bEntries = [.. (Dictionary<CborEncodedValue, CborEncodedValue>)bothBox.GetProperty("Value")!.GetValue(bModel)!];
            Assert.True(bEntries[0].Key.Value.Equals(bIn.Slice(2, 1)));
            Assert.True(bEntries[0].Value.Value.Equals(bIn.Slice(6, 2)));
            bBuf.AsSpan().Fill(0x44);
            Assert.Equal(Convert.FromHexString("02"), bEntries[1].Key.Value.ToArray());
            Assert.Equal(Convert.FromHexString("EE"), bEntries[1].Value.Value.ToArray());
        }

        CborDecodeException keySecond = AssertGetterDecodeError(keyBox, Convert.FromHexString("A1D818D81842112201"));
        Assert.Equal(("EncodedMapProbe.EncodedKeyMapBox.Value.entry", 3, "byte string", "semantic tag"), (keySecond.TypePath, keySecond.Offset, keySecond.Expected, keySecond.Actual));
        CborDecodeException valOther = AssertGetterDecodeError(valBox, Convert.FromHexString("A102C1D8185F41CC41DDFF"));
        Assert.Equal(("EncodedMapProbe.EncodedValMapBox.Value.entry", 2, "tag 24", "1"), (valOther.TypePath, valOther.Offset, valOther.Expected, valOther.Actual));

        CborDecodeException keyThird = AssertGetterDecodeError(keyBox, Convert.FromHexString("A1D818D818D81841AA01"));
        Assert.Equal("EncodedMapProbe.EncodedKeyMapBox.Value.entry", keyThird.TypePath);
        Assert.Equal("byte string", keyThird.Expected);
        Assert.Equal("semantic tag", keyThird.Actual);
        Assert.Equal(3, keyThird.Offset);

        CborDecodeException valThird = AssertGetterDecodeError(valBox, Convert.FromHexString("A101D818D818D81841AA"));
        Assert.Equal("EncodedMapProbe.EncodedValMapBox.Value.entry", valThird.TypePath);
        Assert.Equal("byte string", valThird.Expected);
        Assert.Equal("semantic tag", valThird.Actual);
        Assert.Equal(4, valThird.Offset);

        CborDecodeException keyWrong = AssertGetterDecodeError(keyBox, Convert.FromHexString("A1616101"));
        Assert.Equal("EncodedMapProbe.EncodedKeyMapBox.Value.entry", keyWrong.TypePath);
        Assert.Equal("text string", keyWrong.Actual);
        Assert.Equal(2, keyWrong.Offset);

        CborDecodeException valWrong = AssertGetterDecodeError(valBox, Convert.FromHexString("A1016161"));
        Assert.Equal("EncodedMapProbe.EncodedValMapBox.Value.entry", valWrong.TypePath);
        Assert.Equal("text string", valWrong.Actual);
        Assert.Equal(3, valWrong.Offset);
    }

    [Fact]
    public void SyntheticDefiniteListGetterRefusesAnIndefiniteArray()
    {
        Type boxType = CompileCollectionProbe("DefiniteListGetterProbe", """
            [CborSerializable, CborList]
            public readonly partial record struct DefiniteListBox : ICborType
            {
                [CborOrder(0), CborDefinite]
                public partial List<ulong> Value { get; }
            }
            """).GetType("DefiniteListGetterProbe.DefiniteListBox", throwOnError: true)!;

        (object model, int consumed) = ReadBox(boxType, Convert.FromHexString("81820102"));
        Assert.Equal(4, consumed);
        List<ulong> values = (List<ulong>)boxType.GetProperty("Value")!.GetValue(model)!;
        Assert.Equal(2, values.Count);
        Assert.Equal(1UL, values[0]);
        Assert.Equal(2UL, values[1]);

        _ = AssertGetterDecodeError(boxType, Convert.FromHexString("819F0102FF"));
    }

    [Fact]
    public void SyntheticListOfAGenericOverTheOwnersParameterCompiles()
    {
        Type boxType = CompileCollectionProbe("GenericItemListProbe", """
            [CborSerializable, CborList]
            public partial record Box<T>([CborOrder(0)] List<CborOption<T>> Items) : CborRecord;
            """).GetType("GenericItemListProbe.Box`1", throwOnError: true)!;

        Assert.True(boxType.IsGenericTypeDefinition);
    }

    // The generated code names the codec's types from the global namespace, so a namespace with a Chrysalis of its own compiles.
    [Fact]
    public void SyntheticCollectionsCompileInANamespaceWithAChrysalisOfItsOwn()
    {
        Assembly assembly = CompileCollectionProbe("Acme.Chrysalis.Contracts", """
            [CborSerializable, CborList]
            public partial record Holder(
                [CborOrder(0)] List<long> Items,
                [CborOrder(1)] Dictionary<long, long> Map,
                [CborOrder(2)] List<KeyValuePair<long, long>> Pairs,
                [CborOrder(3)] CborLabel Label) : CborRecord;
            [CborSerializable]
            public readonly partial record struct PairBox : ICborType
            {
                public partial List<KeyValuePair<long, long>> Value { get; }
            }
            """);
        Type holder = assembly.GetType("Acme.Chrysalis.Contracts.Holder", throwOnError: true)!;
        Type pairBox = assembly.GetType("Acme.Chrysalis.Contracts.PairBox", throwOnError: true)!;
        byte[] wire = Convert.FromHexString("849F01FFBF0203FFBF0405FF06");

        (object model, int consumed) = ReadBox(holder, wire);
        Assert.Equal(wire.Length, consumed);
        Assert.Equal(wire, SerializeICbor(holder, model));
        (object pairs, _) = ReadBox(pairBox, Convert.FromHexString("BF0405FF"));
        _ = Assert.Single((System.Collections.ICollection)pairBox.GetProperty("Value")!.GetValue(pairs)!);
    }

    // A [CborSize] below 1 cuts no chunk: a byte string longer than it is refused when written, where 0 wrote empty chunks without end.
    [Fact]
    public void AChunkSizeBelowOneRefusesALongerByteStringAtWrite()
    {
        Type type = CompileCollectionProbe("ChunkSizeProbe", "[CborSerializable, CborList] public partial record Sized([CborOrder(0), CborSize(0)] byte[] Payload) : CborRecord;")
            .GetType("ChunkSizeProbe.Sized", throwOnError: true)!;
        byte[] empty = [];
        byte[] one = [0x01];
        Assert.Equal(Convert.FromHexString("8140"), SerializeICbor(type, Activator.CreateInstance(type, empty)!));
        TargetInvocationException failure = Assert.Throws<TargetInvocationException>(() => SerializeICbor(type, Activator.CreateInstance(type, one)!));
        CborValidationException refusal = Assert.IsType<CborValidationException>(failure.InnerException);
        Assert.Equal(("CborSize", "chunk size of 1 or more", "chunk size 0"), (refusal.TypePath, refusal.Expected, refusal.Actual));
    }

    // A member typed by the name of a primitive, UInt64, System.Int64 or Nullable<long>, reads and writes as its keyword does.
    [Fact]
    public void AMemberTypedByAPrimitivesNameIsThatPrimitive()
    {
        Type type = CompileCollectionProbe("PrimitiveNameProbe", "[CborSerializable, CborList] public partial record Named([CborOrder(0)] UInt64 Amount, [CborOrder(1)] System.Int64 Fee, [CborOrder(2)] Nullable<long> Tip) : CborRecord;")
            .GetType("PrimitiveNameProbe.Named", throwOnError: true)!;
        byte[] wire = Convert.FromHexString("83052007");
        (object model, int consumed) = ReadBox(type, wire);
        Assert.Equal((wire.Length, 5UL, -1L, 7L), (consumed, (ulong)type.GetProperty("Amount")!.GetValue(model)!, (long)type.GetProperty("Fee")!.GetValue(model)!, (long)type.GetProperty("Tip")!.GetValue(model)!));
        Assert.Equal(wire, SerializeICbor(type, Activator.CreateInstance(type, 5UL, -1L, 7L)!));
    }
}
