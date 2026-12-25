using System.Reflection;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    [Fact]
    public void SyntheticCborMapNullableGenericNestedListValueUnionAndPrimitiveCoexist()
    {
        Assembly assembly = CompileCollectionProbe("CborMapProbe", """
            [CborSerializable, CborMap]
            public readonly partial record struct NullableMapBox : ICborType
            {
                [CborProperty(0)] public partial CborMap<int, string?>? Optional { get; }
            }

            [CborSerializable, CborMap]
            public readonly partial record struct GenericMapBox<TKey, TValue> : ICborType where TKey : notnull
            {
                [CborProperty(0)] public partial CborMap<TKey, TValue> Items { get; }
            }

            [CborSerializable]
            public readonly partial record struct NestedMapBox : ICborType
            {
                public partial CborMap<int, CborMap<int, ulong>> Value { get; }
            }

            [CborSerializable, CborUnion]
            public partial interface IMapOrListUnion : ICborType;

            [CborSerializable]
            public readonly partial record struct MapOfListCase : IMapOrListUnion
            {
                public partial CborMap<int, CborList<int>> Value { get; }
            }

            [CborSerializable]
            public readonly partial record struct ListCase : IMapOrListUnion
            {
                public partial CborList<int> Value { get; }
            }

            [CborSerializable]
            public readonly partial record struct PrimitiveMapHolder : ICborType
            {
                public partial CborMap Value { get; }
            }
            """);

        // (a) Nullable CborMap<int, string?>? (no CS8639; absent, null, and non-null round-trips)
        Type nullableBox = assembly.GetType("CborMapProbe.NullableMapBox", throwOnError: true)!;
        PropertyInfo optProp = nullableBox.GetProperty("Optional")!;
        Assert.Null(optProp.GetValue(ReadBox(nullableBox, Convert.FromHexString("A0")).Model));
        Assert.Null(optProp.GetValue(ReadBox(nullableBox, Convert.FromHexString("A100F6")).Model));
        object nonNull = ReadBox(nullableBox, Convert.FromHexString("A100A101626869")).Model;
        CborMap<int, string?> optMap = Assert.IsType<CborMap<int, string?>>(optProp.GetValue(nonNull));
        Assert.Equal("hi", optMap[1]);

        // (b) Open generic GenericMapBox<int, ulong>
        Type genericBox = assembly.GetType("CborMapProbe.GenericMapBox`2", throwOnError: true)!
            .MakeGenericType(typeof(int), typeof(ulong));
        object genModel = ReadBox(genericBox, Convert.FromHexString("A100A10207")).Model;
        CborMap<int, ulong> genItems = Assert.IsType<CborMap<int, ulong>>(genericBox.GetProperty("Items")!.GetValue(genModel));
        Assert.Equal(7UL, genItems[2]);

        // (c) Nested CborMap<int, CborMap<int, ulong>>
        Type nestedBox = assembly.GetType("CborMapProbe.NestedMapBox", throwOnError: true)!;
        object nestedModel = ReadBox(nestedBox, Convert.FromHexString("A101A10209")).Model;
        CborMap<int, CborMap<int, ulong>> nestedMap =
            Assert.IsType<CborMap<int, CborMap<int, ulong>>>(nestedBox.GetProperty("Value")!.GetValue(nestedModel));
        Assert.Equal(9UL, nestedMap[1][2]);

        // (d, f) CborMap<int, CborList<int>> container & union dispatch on major type 5 (kills control-m5 & control-m6!)
        Type unionType = assembly.GetType("CborMapProbe.IMapOrListUnion", throwOnError: true)!;
        Type mapCase = assembly.GetType("CborMapProbe.MapOfListCase", throwOnError: true)!;
        Type listCase = assembly.GetType("CborMapProbe.ListCase", throwOnError: true)!;
        object resolvedMap = ReadBox(unionType, Convert.FromHexString("A101820304")).Model;
        Assert.Equal(mapCase, resolvedMap.GetType());
        CborMap<int, CborList<int>> mapOfList = Assert.IsType<CborMap<int, CborList<int>>>(mapCase.GetProperty("Value")!.GetValue(resolvedMap));
        Assert.Equal([3, 4], [.. mapOfList[1]]);
        // Direct container rejects array as "map" (kills control-m6!)
        CborDecodeException wrongMajor = Assert.Throws<CborDecodeException>(() =>
        {
            try { _ = ReadBox(mapCase, Convert.FromHexString("820304")); }
            catch (TargetInvocationException ex) when (ex.InnerException is not null) { throw ex.InnerException; }
        });
        Assert.Equal("map", wrongMajor.Expected);
        object resolvedList = ReadBox(unionType, Convert.FromHexString("820304")).Model;
        Assert.Equal(listCase, resolvedList.GetType());

        // (g) Coexistence with non-generic CborMap : CborPrimitive
        Type primHolder = assembly.GetType("CborMapProbe.PrimitiveMapHolder", throwOnError: true)!;
        Assert.Equal(typeof(CborMap), primHolder.GetProperty("Value")!.PropertyType);
    }

    [Theory]
    [InlineData("PlutusData(0)", "byte[]")]
    [InlineData("PlutusData(0)", "ReadOnlyMemory<byte>")]
    [InlineData("CborSerializable, CborConstr(0)", "byte[]")]
    [InlineData("CborSerializable, CborConstr(0)", "ReadOnlyMemory<byte>")]
    public void PlutusCborMapWithBytesEmitsChcb004(string encoding, string keyType)
    {
        string source = $$"""
            using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace CborMapChcb004Probe;
            [{{encoding}}]
            public readonly partial record struct BadPlutusMap : ICborType
            {
                [CborOrder(0)] public partial CborMap<{{keyType}}, int> Items { get; }
            }
            """;
        CSharpCompilation compilation = CreateCompilation("CborMapChcb004Probe", source);
        GeneratorDriverRunResult result = CreateDriver().RunGenerators(compilation, cancellationToken: CancellationToken.None).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, d => d.Id == "CHCB004");
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    private static byte[] SerializeICbor(Type type, object model) =>
        (byte[])typeof(CborSerializer).GetMethod("Serialize")!.MakeGenericMethod(type).Invoke(null, [model])!;

    [Fact]
    public void OuterNullabilityPreservesInnerNullableCollectionTypeArguments()
    {
        Assembly assembly = CompileCollectionProbe("OuterNullabilityProbe", """
            [CborSerializable]
            public readonly partial record struct BoxListMap : ICborType
            {
                public partial List<CborMap<int, int?>> Value { get; }
            }

            [CborSerializable]
            public readonly partial record struct BoxDictMap : ICborType
            {
                public partial Dictionary<int, CborMap<int, int?>> Value { get; }
            }
            """);

        Type boxListType = assembly.GetType("OuterNullabilityProbe.BoxListMap", throwOnError: true)!;
        byte[] listWire = Convert.FromHexString("81A10105");
        (object listModel, int listConsumed) = ReadBox(boxListType, listWire);
        Assert.Equal(listWire.Length, listConsumed);
        List<CborMap<int, int?>> decodedList =
            Assert.IsType<List<CborMap<int, int?>>>(boxListType.GetProperty("Value")!.GetValue(listModel));
        Assert.Equal(5, Assert.Single(decodedList)[1]);
        object createdList = boxListType.GetMethod("Create")!.Invoke(null,
            [new List<CborMap<int, int?>> { CborMap<int, int?>.Create([new(1, 5)]) }])!;
        Assert.Equal(listWire, SerializeICbor(boxListType, createdList));

        Type boxDictType = assembly.GetType("OuterNullabilityProbe.BoxDictMap", throwOnError: true)!;
        byte[] dictWire = Convert.FromHexString("A102A10105");
        (object dictModel, int dictConsumed) = ReadBox(boxDictType, dictWire);
        Assert.Equal(dictWire.Length, dictConsumed);
        Dictionary<int, CborMap<int, int?>> decodedDict =
            Assert.IsType<Dictionary<int, CborMap<int, int?>>>(boxDictType.GetProperty("Value")!.GetValue(dictModel));
        Assert.Equal(5, decodedDict[2][1]);
        object createdDict = boxDictType.GetMethod("Create")!.Invoke(null,
            [new Dictionary<int, CborMap<int, int?>> { [2] = CborMap<int, int?>.Create([new(1, 5)]) }])!;
        Assert.Equal(dictWire, SerializeICbor(boxDictType, createdDict));
    }

    [Fact]
    public void ExternalCardanoCoreDictionaryUsesPublicCborMapKeyComparer()
    {
        const string ns = "Chrysalis.Codec.Types.Cardano.Core.ExtensionModels";
        const string decl = """
            [CborSerializable]
            public readonly partial record struct ExtLedgerDictBox : ICborType
            {
                public partial Dictionary<uint, uint> Value { get; }
            }
            """;
        Assembly assembly = CompileCollectionProbe(ns, decl);

        string source = $$"""
            #nullable enable
            global using System;
            global using System.Collections.Generic;
            global using System.Linq;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace {{ns}};
            {{decl}}
            """;
        GeneratorDriverRunResult genResult = CreateDriver().RunGenerators(CreateCompilation(ns, source), cancellationToken: CancellationToken.None).GetRunResult();
        string generated = genResult.Results.Single().GeneratedSources
            .Single(s => s.HintName == $"{ns}.ExtLedgerDictBox.Serializer.g.cs")
            .SourceText.ToString();
        Assert.Contains("global::Chrysalis.Codec.Types.CborMap<uint, uint>.KeyComparer", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("LedgerKeyComparers", generated, StringComparison.Ordinal);

        Type extType = assembly.GetType($"{ns}.ExtLedgerDictBox", throwOnError: true)!;
        byte[] wire = Convert.FromHexString("A10102");
        (object model, int consumed) = ReadBox(extType, wire);
        Assert.Equal(wire.Length, consumed);
        Dictionary<uint, uint> dict = Assert.IsType<Dictionary<uint, uint>>(extType.GetProperty("Value")!.GetValue(model));
        Assert.Equal(2u, dict[1u]);
        object created = extType.GetMethod("Create")!.Invoke(null, [new Dictionary<uint, uint> { [1u] = 2u }])!;
        Assert.Equal(wire, SerializeICbor(extType, created));
    }

    // CborAny, one whole item, as the key or the value of a pair list.
    [Theory]
    [InlineData("CborAny", "int", "A2F6018002")]
    [InlineData("int", "CborAny", "A201F60280")]
    [InlineData("CborAny", "CborAny", "A2F6808001")]
    // An indefinite-length map, a repeated key, and tagged, nested and indefinite-length items.
    [InlineData("int", "CborAny", "BF01F60280FF")]
    [InlineData("CborAny", "int", "A2F601F602")]
    [InlineData("int", "CborAny", "A201C24101029F820304FF")]
    public void APairListHoldsAnOpaqueKeyOrValue(string key, string value, string hex)
    {
        Type box = CompileCollectionProbe("OpaquePairProbe", $$"""
            [CborSerializable]
            public readonly partial record struct PairBox : ICborType
            {
                public partial List<KeyValuePair<{{key}}, {{value}}>> Value { get; }
            }
            """).GetType("OpaquePairProbe.PairBox", throwOnError: true)!;
        byte[] wire = Convert.FromHexString(hex);

        (object model, int consumed) = ReadBox(box, wire);
        Assert.Equal(wire.Length, consumed);
        object pairs = box.GetProperty("Value")!.GetValue(model)!;
        Assert.Equal(2, ((System.Collections.ICollection)pairs).Count);
        Assert.Equal(wire, SerializeICbor(box, box.GetMethod("Create")!.Invoke(null, [pairs])!));
    }

    // A lone break byte is no item: a record class's opaque map value refuses it, as the runtime codec does.
    [Fact]
    public void AClassMapRefusesALoneBreakAsAnOpaqueValue()
    {
        Type box = CompileCollectionProbe("OpaqueClassProbe", """
            [CborSerializable, CborMap]
            public partial record ClassBox([CborProperty(1)] CborAny Value) : CborRecord;
            """).GetType("OpaqueClassProbe.ClassBox", throwOnError: true)!;
        TargetInvocationException refused = Assert.Throws<TargetInvocationException>(() => ReadBox(box, Convert.FromHexString("A101FF")));
        _ = Assert.IsType<CborDecodeException>(refused.InnerException);
    }

    // A record struct read on its own refuses a lone break too: as a map value, as a field of a definite list and as its one member.
    [Fact]
    public void ARecordStructRefusesALoneBreakAsAnItem()
    {
        Assembly assembly = CompileCollectionProbe("OpaqueStructProbe", """
            [CborSerializable, CborMap]
            public readonly partial record struct Keyed : ICborType { [CborProperty(1)] public partial CborAny Value { get; } }
            [CborSerializable, CborList]
            public readonly partial record struct Listed : ICborType { [CborOrder(0)] public partial int First { get; } [CborOrder(1)] public partial CborAny Value { get; } }
            [CborSerializable]
            public readonly partial record struct Held : ICborType { public partial CborAny Value { get; } }
            """);
        foreach ((string name, string hex) in new[] { ("Keyed", "A101FF"), ("Listed", "8201FF"), ("Held", "FF") })
        {
            _ = Assert.Throws<TargetInvocationException>(() => ReadBox(assembly.GetType($"OpaqueStructProbe.{name}", throwOnError: true)!, Convert.FromHexString(hex)));
        }
    }

    // The attribute's own example: a record class read from a map refuses a missing required key, as a record struct and a list do.
    [Fact]
    public void AMapRecordClassRefusesAMissingRequiredKey()
    {
        Type body = CompileCollectionProbe("CborMapExampleProbe", """
            using Chrysalis.Codec.Types.Cardano.Core.Transaction;

            [CborSerializable]
            [CborMap]
            public partial record TransactionBody(
                [CborProperty(0)] CborList<TransactionInput> Inputs,
                [CborProperty(1)] CborList<TransactionOutput> Outputs,
                [CborProperty(2)] ulong Fee
            ) : CborRecord;
            """).GetType("CborMapExampleProbe.TransactionBody", throwOnError: true)!;

        byte[] wire = Convert.FromHexString("A30080018002182A");
        (object model, int consumed) = ReadBox(body, wire);
        Assert.Equal(wire.Length, consumed);
        Assert.Equal(42UL, body.GetProperty("Fee")!.GetValue(model));
        object created = body.GetMethod("Create")!.Invoke(null, [body.GetProperty("Inputs")!.GetValue(model), body.GetProperty("Outputs")!.GetValue(model), 42UL])!;
        Assert.Equal(wire, SerializeICbor(body, created));

        CborDecodeException noFee = Refused("A200800180");
        Assert.Equal("CborMapExampleProbe.TransactionBody.Fee", noFee.TypePath);
        Assert.Equal(5, noFee.Offset);
        Assert.Equal("required field", noFee.Expected);
        Assert.Equal("missing", noFee.Actual);
        Assert.Equal("CborMapExampleProbe.TransactionBody.Inputs", Refused("A2018002182A").TypePath);

        CborDecodeException Refused(string hex)
        {
            TargetInvocationException failure = Assert.Throws<TargetInvocationException>(() => ReadBox(body, Convert.FromHexString(hex)));
            return Assert.IsType<CborDecodeException>(failure.InnerException);
        }
    }

    // A string key reads, writes and is refused when missing, in a record class as in a record struct.
    [Fact]
    public void AStringKeyedMapCompilesAndRoundTrips()
    {
        Assembly assembly = CompileCollectionProbe("StringKeyProbe", """
            [CborSerializable, CborMap]
            public partial record Meta([CborProperty("name")] string Name) : CborRecord;

            [CborSerializable, CborMap]
            public readonly partial record struct MetaView : ICborType
            {
                [CborProperty("name")] public partial string Name { get; }
            }
            """);
        byte[] wire = Convert.FromHexString("A1646E616D65626869");
        RoundTrip(assembly.GetType("StringKeyProbe.Meta", throwOnError: true)!);
        RoundTrip(assembly.GetType("StringKeyProbe.MetaView", throwOnError: true)!);

        void RoundTrip(Type type)
        {
            (object model, int consumed) = ReadBox(type, wire);
            Assert.Equal(wire.Length, consumed);
            Assert.Equal("hi", type.GetProperty("Name")!.GetValue(model));
            Assert.Equal(wire, SerializeICbor(type, type.GetMethod("Create")!.Invoke(null, ["hi"])!));
            TargetInvocationException failure = Assert.Throws<TargetInvocationException>(() => ReadBox(type, Convert.FromHexString("A0")));
            Assert.Equal($"{type.FullName}.Name", Assert.IsType<CborDecodeException>(failure.InnerException).TypePath);
        }
    }

    // A key with a backslash or a quote is read and written as it is given, in a record class as in a record struct.
    [Theory]
    [InlineData(@"""a\\b""", "63615C62")]
    [InlineData(@"""q\""t""", "63712274")]
    public void AStringKeyIsWrittenAsItIsGiven(string key, string keyHex)
    {
        Assembly assembly = CompileCollectionProbe("EscapedKeyProbe", $$"""
            [CborSerializable, CborMap]
            public partial record Keyed([CborProperty({{key}})] int Amount) : CborRecord;

            [CborSerializable, CborMap]
            public readonly partial record struct KeyedView : ICborType
            {
                [CborProperty({{key}})] public partial int Amount { get; }
            }
            """);
        byte[] wire = Convert.FromHexString($"A1{keyHex}01");
        Type keyed = assembly.GetType("EscapedKeyProbe.Keyed", throwOnError: true)!;
        object model = RoundTrip(keyed);
        _ = RoundTrip(assembly.GetType("EscapedKeyProbe.KeyedView", throwOnError: true)!);
        Assert.Equal(wire, SerializeICbor(keyed, Activator.CreateInstance(keyed, 1)!));
        keyed.GetProperty("Amount")!.SetValue(model, 2);
        Assert.Equal(Convert.FromHexString($"A1{keyHex}02"), SerializeICbor(keyed, model));

        object RoundTrip(Type type)
        {
            (object read, int consumed) = ReadBox(type, wire);
            Assert.Equal(wire.Length, consumed);
            Assert.Equal(1, type.GetProperty("Amount")!.GetValue(read));
            Assert.Equal(wire, SerializeICbor(type, type.GetMethod("Create")!.Invoke(null, [1])!));
            return read;
        }
    }

    // A list or dictionary member of a map record class reads as a list record reads it; a null one is left out of the map.
    [Fact]
    public void AMapRecordClassReadsListAndDictionaryMembers()
    {
        Type holdings = CompileCollectionProbe("MapMemberProbe", """
            [CborSerializable, CborMap]
            public partial record Holdings(
                [CborProperty(0)] List<long> Amounts,
                [CborProperty(1)] Dictionary<int, string> Labels,
                [CborProperty(2)] List<long>? Extra = null) : CborRecord;
            """).GetType("MapMemberProbe.Holdings", throwOnError: true)!;

        byte[] wire = Convert.FromHexString("A20082010201A101626869");
        (object model, int consumed) = ReadBox(holdings, wire);
        Assert.Equal(wire.Length, consumed);
        List<long> amounts = Assert.IsType<List<long>>(holdings.GetProperty("Amounts")!.GetValue(model));
        Assert.Equal([1L, 2L], amounts);
        Dictionary<int, string> labels = Assert.IsType<Dictionary<int, string>>(holdings.GetProperty("Labels")!.GetValue(model));
        Assert.Equal("hi", labels[1]);
        Assert.Null(holdings.GetProperty("Extra")!.GetValue(model));
        Assert.Equal(wire, SerializeICbor(holdings, holdings.GetMethod("Create")!.Invoke(null, [amounts, labels, null])!));

        byte[] withExtra = Convert.FromHexString("A30082010201A101626869028103");
        object? extra = holdings.GetProperty("Extra")!.GetValue(ReadBox(holdings, withExtra).Model);
        Assert.Equal(3L, Assert.Single(Assert.IsType<List<long>>(extra)));
        Assert.Equal(withExtra, SerializeICbor(holdings, holdings.GetMethod("Create")!.Invoke(null, [amounts, labels, extra])!));
    }

    // A [CborUnionHint] member of a map record class is read through the case its discriminant names, as a list reads it, whichever of the two keys comes first.
    [Fact]
    public void AMapRecordClassReadsAHintedMemberThroughItsHint()
    {
        Type map = CompileCollectionProbe("MapHintProbe", """
            [CborSerializable, CborUnion] public partial interface IShape : ICborType;
            [CborSerializable, CborList] public partial record A(long X) : CborRecord, IShape;
            [CborSerializable, CborList] public partial record B(long X) : CborRecord, IShape;
            [CborSerializable, CborMap]
            public partial record M([CborProperty(0)] int Kind, [CborProperty(1), CborUnionHint("Kind", 0, typeof(A)), CborUnionHint("Kind", 1, typeof(B))] IShape Item) : CborRecord;
            """, "CHCB002").GetType("MapHintProbe.M", throwOnError: true)!;

        foreach (string wire in new[] { "A20001018105", "A20181050001" })
        {
            (object model, int consumed) = ReadBox(map, Convert.FromHexString(wire));
            Assert.Equal(wire.Length / 2, consumed);
            Assert.Equal("MapHintProbe.B", map.GetProperty("Item")!.GetValue(model)!.GetType().FullName);
        }
    }

    // A hinted member or its discriminant named with @ (a keyword) builds, and the member is read through the case its discriminant names,
    // whether the hint gives that name with its @ or without it, as nameof does.
    [Theory]
    [InlineData("int Kind", "Kind", "IShape @object", "object")]
    [InlineData("int @class", "@class", "IShape Item", "Item")]
    [InlineData("int @class", "class", "IShape Item", "Item")]
    public void AMapRecordClassWithAKeywordNamedHintBuilds(string discriminant, string hintName, string member, string memberName)
    {
        Type map = CompileCollectionProbe("MapKeywordHintProbe", $$"""
            [CborSerializable, CborUnion] public partial interface IShape : ICborType;
            [CborSerializable, CborList] public partial record A(long X) : CborRecord, IShape;
            [CborSerializable, CborList] public partial record B(long X) : CborRecord, IShape;
            [CborSerializable, CborMap]
            public partial record M([CborProperty(0)] {{discriminant}}, [CborProperty(1), CborUnionHint("{{hintName}}", 0, typeof(A)), CborUnionHint("{{hintName}}", 1, typeof(B))] {{member}}) : CborRecord;
            """, "CHCB002").GetType("MapKeywordHintProbe.M", throwOnError: true)!;

        (object model, int consumed) = ReadBox(map, Convert.FromHexString("A20001018105"));
        Assert.Equal(6, consumed);
        Assert.NotNull(map.GetProperty(memberName)!.GetValue(model));
    }

    // A member named with @ (a keyword) builds where the generated code names a local after it: a list or dictionary member of a map class,
    // a member of a list class and the one member of a class. Write and Create give the bytes, and Read takes back the members they hold.
    [Fact]
    public void AMemberNamedByAKeywordBuilds()
    {
        Assembly assembly = CompileCollectionProbe("KeywordMemberProbe", """
            [CborSerializable, CborMap]
            public partial record M([CborProperty(0)] List<long> @event, [CborProperty(1)] Dictionary<long, long> @params) : CborRecord;
            [CborSerializable, CborList] public partial record L(long @class, List<long> @object) : CborRecord;
            [CborSerializable] public partial record W(List<long> @class) : CborRecord;
            """);
        foreach ((string name, string[] members, object[] values, string wire) in new (string, string[], object[], string)[]
        {
            ("M", ["event", "params"], [new List<long> { 1 }, new Dictionary<long, long> { [2] = 3 }], "A200810101A10203"),
            ("L", ["class", "object"], [4L, new List<long> { 5 }], "82048105"),
            ("W", ["class"], [new List<long> { 6 }], "8106"),
        })
        {
            Type type = assembly.GetType($"KeywordMemberProbe.{name}", throwOnError: true)!;
            Assert.Equal(wire, WriteBox(type, Activator.CreateInstance(type, values)!));
            Assert.Equal(wire, WriteBox(type, type.GetMethod("Create")!.Invoke(null, values)!));
            (object read, int consumed) = ReadBox(type, Convert.FromHexString(wire));
            Assert.Equal(wire.Length / 2, consumed);
            Assert.Equal(wire, WriteBox(type, Activator.CreateInstance(type, [.. members.Select(member => type.GetProperty(member)!.GetValue(read))])!));
        }
    }

    // An edit of a member named with @ (a keyword) is written: a type whose member the generator does not declare keeps no bytes.
    [Fact]
    public void AnEditOfAMemberNamedByAKeywordIsWritten()
    {
        Type type = CompileCollectionProbe("KeywordEditProbe", """
            [CborSerializable, CborList] public partial record T([property: CborOrder(0)] long @class) : CborRecord;
            """).GetType("KeywordEditProbe.T", throwOnError: true)!;
        object model = ReadBox(type, Convert.FromHexString("8101")).Model;
        type.GetProperty("class")!.SetValue(model, 5L);
        Assert.Equal("8105", WriteBox(type, model));
    }

    // nameof(@class) gives the name without its @, and the getter of a record struct still switches on the member.
    [Fact]
    public void ARecordStructHintNamesAKeywordDiscriminant()
    {
        Type type = CompileCollectionProbe("KeywordHintViewProbe", """
            [CborSerializable, CborUnion] public partial interface IShape : ICborType;
            [CborSerializable, CborList] public partial record A(long X) : CborRecord, IShape;
            [CborSerializable, CborList] public partial record B(long X) : CborRecord, IShape;
            [CborSerializable, CborList]
            public readonly partial record struct S : ICborType
            {
                [CborOrder(0)] public partial int @class { get; }
                [CborOrder(1), CborUnionHint(nameof(@class), 0, typeof(A)), CborUnionHint(nameof(@class), 1, typeof(B))] public partial IShape Item { get; }
            }
            """, "CHCB002").GetType("KeywordHintViewProbe.S", throwOnError: true)!;
        object model = ReadBox(type, Convert.FromHexString("82018105")).Model;
        Assert.Equal("KeywordHintViewProbe.B", type.GetProperty("Item")!.GetValue(model)!.GetType().FullName);
    }
}
