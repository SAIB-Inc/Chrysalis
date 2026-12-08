using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Chrysalis.Codec.Test;

// X47: the generated text of a type that contains itself starts its Read and Write with the stack check, `CborFreshStackWire.ShouldHop()`; nothing else changes.
public partial class GeneratorIsolationTests
{
    private const string X47Usings = """
        #nullable enable
        global using System;
        global using System.Collections.Generic;
        global using System.Linq;
        using Chrysalis.Codec.Serialization;
        using Chrysalis.Codec.Serialization.Attributes;
        using Chrysalis.Codec.Types;
        namespace X47Probe;
        """;

    private const string X47Chain = """
        [CborSerializable, CborUnion] public partial interface IChain : ICborType;
        [CborSerializable, CborConstr(0)] public partial record Link([CborOrder(0)] IChain Next) : CborRecord, IChain;
        [CborSerializable, CborConstr(1)] public partial record End() : CborRecord, IChain;
        """;

    [Fact]
    public void X47G1_InterfaceUnionHoldsTheGuardAndItsCasesDoNot()
    {
        GeneratorDriver driver = X47Generate(X47Chain);
        X47AssertGuarded(GeneratedText(driver, "X47Probe.IChain"), "X47Probe.IChain");
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.Link"));
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.End"));
    }

    [Fact]
    public void X47G2_StructUnionHoldsTheGuardInReadAndWrite()
    {
        GeneratorDriver driver = X47Generate("""
            [CborSerializable, CborUnion] public readonly partial union Tree(Leaf, Node) : ICborType;
            [CborSerializable, CborConstr(0)] public partial record Leaf() : CborRecord;
            [CborSerializable, CborConstr(1)] public partial record Node([CborOrder(0)] Tree Left, [CborOrder(1)] Tree Right) : CborRecord;
            """);
        X47AssertGuarded(GeneratedText(driver, "X47Probe.Tree"), "X47Probe.Tree");
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.Leaf"));
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.Node"));
    }

    [Fact]
    public void X47G3_RecordWithAFieldOfItsOwnTypeHoldsTheGuard()
    {
        GeneratorDriver driver = X47Generate("""
            [CborSerializable, CborList] public partial record Self([CborOrder(0)] long Value, [CborOrder(1)] Self? Next) : CborRecord;
            """);
        X47AssertGuarded(GeneratedText(driver, "X47Probe.Self"), "X47Probe.Self");
    }

    [Fact]
    public void X47G4_ListItemOfItsOwnTypeHoldsTheGuard()
    {
        GeneratorDriver driver = X47Generate("""
            [CborSerializable, CborList] public partial record Bag([CborOrder(0)] List<Bag> Items) : CborRecord;
            """);
        X47AssertGuarded(GeneratedText(driver, "X47Probe.Bag"), "X47Probe.Bag");
    }

    [Fact]
    public void X47G5_DictionaryValueOfItsOwnTypeHoldsTheGuard()
    {
        GeneratorDriver driver = X47Generate("""
            [CborSerializable, CborList] public partial record Dict([CborOrder(0)] Dictionary<int, Dict> Items) : CborRecord;
            """);
        X47AssertGuarded(GeneratedText(driver, "X47Probe.Dict"), "X47Probe.Dict");
    }

    [Fact]
    public void X47G6_NullableFieldOfTheUnionTypeHoldsTheGuardOnTheUnion()
    {
        GeneratorDriver driver = X47Generate("""
            [CborSerializable, CborUnion] public partial interface IMaybe : ICborType;
            [CborSerializable, CborConstr(0)] public partial record Some([CborOrder(0)] IMaybe? Rest) : CborRecord, IMaybe;
            [CborSerializable, CborConstr(1)] public partial record Stop([CborOrder(0)] int Code) : CborRecord, IMaybe;
            """);
        X47AssertGuarded(GeneratedText(driver, "X47Probe.IMaybe"), "X47Probe.IMaybe");
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.Some"));
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.Stop"));
    }

    [Fact]
    public void X47G7_GenericUnionThatSpellsItsParameterTheSameHoldsTheGuard()
    {
        GeneratorDriver driver = X47Generate("""
            [CborSerializable, CborUnion] public partial interface IGenChain<T> : ICborType;
            [CborSerializable, CborConstr(0)] public partial record GenLink<T>([CborOrder(0)] IGenChain<T> Next) : CborRecord, IGenChain<T>;
            [CborSerializable, CborConstr(1)] public partial record GenEnd<T>() : CborRecord, IGenChain<T>;
            """);
        X47AssertGuarded(GeneratedText(driver, "X47Probe.IGenChain`T`"), "X47Probe.IGenChain<T>");
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.GenLink`T`"));
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.GenEnd`T`"));
    }

    [Fact]
    public void X47G8_AbstractRecordUnionWhoseCaseHoldsItHoldsTheGuard()
    {
        GeneratorDriver driver = X47Generate("""
            [CborSerializable, CborUnion] public abstract partial record Tree : CborRecord;
            [CborSerializable, CborConstr(0)] public partial record Leaf() : Tree;
            [CborSerializable, CborConstr(1)] public partial record Node([CborOrder(0)] Tree Left, [CborOrder(1)] Tree Right) : Tree;
            """);
        X47AssertGuarded(GeneratedText(driver, "X47Probe.Tree"), "X47Probe.Tree");
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.Leaf"));
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.Node"));
    }

    // Each case reads the other directly through its hint, so the cycle never enters the union's Read: the classes hold the guard.
    [Fact]
    public void X47G9_ClassesThatHoldEachOtherThroughHintedFieldsHoldTheGuard()
    {
        GeneratorDriver driver = X47Generate("""
            [CborSerializable, CborUnion] public partial interface IHinted : ICborType;
            [CborSerializable, CborConstr(0)] public partial record HintA(
                [CborOrder(0)] int Kind, [CborOrder(1), CborUnionHint("Kind", 0, typeof(HintB))] IHinted Item) : CborRecord, IHinted;
            [CborSerializable, CborConstr(1)] public partial record HintB(
                [CborOrder(0)] int Kind, [CborOrder(1), CborUnionHint("Kind", 0, typeof(HintA))] IHinted Item) : CborRecord, IHinted;
            """);
        X47AssertGuarded(GeneratedText(driver, "X47Probe.HintA"), "X47Probe.HintA");
        X47AssertGuarded(GeneratedText(driver, "X47Probe.HintB"), "X47Probe.HintB");
    }

    // A union told apart by shape adds the level of a nested error in the filter of its handler, not in a new exception.
    [Fact]
    public void X47G10_ShapeUnionHandlerAddsItsLevelInAFilter()
    {
        GeneratorDriver driver = X47Generate("""
            [CborSerializable, CborUnion] public partial interface IShape : ICborType;
            [CborSerializable, CborList] public partial record ShapeEnd([CborOrder(0)] long Value, [CborOrder(1)] string Name) : CborRecord, IShape;
            [CborSerializable, CborList] public partial record ShapeLink([CborOrder(0)] long Value, [CborOrder(1)] IShape Next) : CborRecord, IShape;
            """);
        string generated = GeneratedText(driver, "X47Probe.IShape");
        Assert.Contains("when (CborError.ShouldWrap(error, \"X47Probe.IShape\"))", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("when (error is CborDecodeException or", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void X47B1_BlueprintTreeUnionHoldsTheGuard()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "x47 tree" },
              "definitions": {
                "Tree": { "anyOf": [
                  { "title": "Leaf", "dataType": "constructor", "index": 0, "fields": [] },
                  { "title": "Node", "dataType": "constructor", "index": 1, "fields": [
                    { "title": "left", "$ref": "#/definitions/Tree" },
                    { "title": "right", "$ref": "#/definitions/Tree" }
                  ] }
                ] }
              }
            }
            """;
        const string suffix = ".Serializer.g.cs";
        GeneratorDriverRunResult result = CreateBlueprintDriver("x47-tree.json", blueprint)
            .RunGenerators(CreateCompilation("X47Blueprint", ""), cancellationToken: CancellationToken.None).GetRunResult();
        Assert.Empty(result.Diagnostics);
        GeneratedSourceResult union = Assert.Single(Assert.Single(result.Results).GeneratedSources,
            static generated => generated.HintName.EndsWith(".ITree" + suffix, StringComparison.Ordinal));
        X47AssertGuarded(union.SourceText.ToString(), "global::" + union.HintName[..^suffix.Length]);
    }

    [Fact]
    public void X47N1_UnionThatHoldsItOnlyThroughACborListHasNoGuard()
    {
        GeneratorDriver driver = X47Generate("""
            [CborSerializable, CborUnion] public partial interface IScript : ICborType;
            [CborSerializable, CborConstr(0)] public partial record AllOf([CborOrder(0)] CborList<IScript> Scripts) : CborRecord, IScript;
            [CborSerializable, CborConstr(1)] public partial record Pub([CborOrder(0)] int Key) : CborRecord, IScript;
            """);
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.IScript"));
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.AllOf"));
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.Pub"));
    }

    [Fact]
    public void X47N2_ClassWithAFieldOfAnUnrelatedUnionHasNoGuard()
    {
        GeneratorDriver driver = X47Generate("""
            [CborSerializable, CborUnion] public partial interface IOther : ICborType;
            [CborSerializable, CborConstr(0)] public partial record Plain([CborOrder(0)] int Key) : CborRecord, IOther;
            [CborSerializable, CborConstr(1)] public partial record Flat([CborOrder(0)] long Key) : CborRecord, IOther;
            [CborSerializable, CborConstr(0)] public partial record Holder([CborOrder(0)] IOther Item) : CborRecord;
            """);
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.IOther"));
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.Holder"));
    }

    [Fact]
    public void X47N3_RecordStructCaseWithAMemberOfItsUnionTypeHasNoGuard()
    {
        GeneratorDriver driver = X47Generate("""
            [CborSerializable, CborUnion] public partial interface ILazy : ICborType;
            [CborSerializable, CborConstr(0)] public readonly partial record struct LazyNode : ILazy { [CborOrder(0)] public partial ILazy Inner { get; } }
            [CborSerializable, CborConstr(1)] public readonly partial record struct LazyEnd : ILazy { }
            """);
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.ILazy"));
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.LazyNode"));
    }

    [Fact]
    public void X47N4_UnionWithAHandWrittenReaderHasNoGuard()
    {
        GeneratorDriver driver = X47Generate("""
            [CborSerializable, CborUnion] public partial interface IManual : ICborType
            {
                static IManual Read(ReadOnlyMemory<byte> data, out int bytesConsumed) => throw new NotImplementedException();
            }
            [CborSerializable, CborConstr(0)] public partial record ManualNode([CborOrder(0)] IManual? Inner) : CborRecord, IManual;
            """);
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.IManual"));
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.ManualNode"));
    }

    [Fact]
    public void X47N5_StructWithAHintedMemberHasNoGuard()
    {
        GeneratorDriver driver = X47Generate("""
            [CborSerializable, CborList] public readonly partial record struct Value : ICborType
            {
                [CborOrder(0)] public partial int Kind { get; }
                [CborOrder(1), CborUnionHint("Kind", 0, typeof(Number))] public partial IValue Item { get; }
            }
            [CborSerializable, CborUnion] public partial interface IValue : ICborType;
            [CborSerializable] public readonly partial record struct Number : IValue { public partial int Item { get; } }
            """);
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.Value"));
        X47AssertUnguarded(GeneratedText(driver, "X47Probe.IValue"));
    }

    private static GeneratorDriver X47Generate(string declarations)
    {
        GeneratorDriver driver = CreateDriver().RunGeneratorsAndUpdateCompilation(
            CreateCompilation("X47Probe", X47Usings + "\n" + declarations), out Compilation output, out _);
        string[] errors = [.. output.GetDiagnostics().Concat(driver.GetRunResult().Diagnostics).Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(static diagnostic => diagnostic.ToString())];
        Assert.True(errors.Length == 0, string.Join('\n', errors));
        return driver;
    }

    // The first statement of each two-parameter method of that name when it is that check, as normalised text.
    private static string[] X47Guards(string generated, string method) =>
    [
        .. CSharpSyntaxTree.ParseText(generated, ParseOptions).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Where(declaration => declaration.Identifier.Text == method && declaration.ParameterList.Parameters.Count == 2
                && declaration.Body?.Statements.FirstOrDefault() is IfStatementSyntax { Condition: InvocationExpressionSyntax check }
                && check.ToString().EndsWith("CborFreshStackWire.ShouldHop()", StringComparison.Ordinal))
            .Select(declaration => declaration.Body!.Statements[0].NormalizeWhitespace().ToFullString()),
    ];

    private static void X47AssertGuarded(string generated, string fullName)
    {
        Assert.Contains($"global::Chrysalis.Codec.Serialization.CborFreshStackWire.Read<{fullName}>(Read, data, out bytesConsumed)",
            Assert.Single(X47Guards(generated, "Read")), StringComparison.Ordinal);
        string write = Assert.Single(X47Guards(generated, "Write"));
        Assert.Contains($"global::Chrysalis.Codec.Serialization.CborFreshStackWire.Write<{fullName}>(Write, output, data)", write, StringComparison.Ordinal);
        Assert.Contains("return;", write, StringComparison.Ordinal);
    }

    private static void X47AssertUnguarded(string generated)
    {
        Assert.Empty(X47Guards(generated, "Read"));
        Assert.Empty(X47Guards(generated, "Write"));
    }
}
