using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Chrysalis.Codec.Test;

// The generated text of a type that contains itself starts its Read and Write with the stack check, `CborFreshStackWire.ShouldHop()`; nothing else changes.
public partial class GeneratorIsolationTests
{
    private const string Usings = """
        #nullable enable
        global using System;
        global using System.Collections.Generic;
        global using System.Linq;
        using Chrysalis.Codec.Serialization;
        using Chrysalis.Codec.Serialization.Attributes;
        using Chrysalis.Codec.Types;
        namespace SelfContainingProbe;
        """;

    private const string ChainSource = """
        [CborSerializable, CborUnion] public partial interface IChain : ICborType;
        [CborSerializable, CborConstr(0)] public partial record Link([CborOrder(0)] IChain Next) : CborRecord, IChain;
        [CborSerializable, CborConstr(1)] public partial record End() : CborRecord, IChain;
        """;

    [Fact]
    public void InterfaceUnionHoldsTheGuardAndItsCasesDoNot()
    {
        GeneratorDriver driver = GenerateSelfContaining(ChainSource);
        AssertGuarded(GeneratedText(driver, "SelfContainingProbe.IChain"), "SelfContainingProbe.IChain");
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.Link"));
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.End"));
    }

    [Fact]
    public void StructUnionHoldsTheGuardInReadAndWrite()
    {
        GeneratorDriver driver = GenerateSelfContaining("""
            [CborSerializable, CborUnion] public readonly partial union Tree(Leaf, Node) : ICborType;
            [CborSerializable, CborConstr(0)] public partial record Leaf() : CborRecord;
            [CborSerializable, CborConstr(1)] public partial record Node([CborOrder(0)] Tree Left, [CborOrder(1)] Tree Right) : CborRecord;
            """);
        AssertGuarded(GeneratedText(driver, "SelfContainingProbe.Tree"), "SelfContainingProbe.Tree");
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.Leaf"));
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.Node"));
    }

    [Fact]
    public void RecordWithAFieldOfItsOwnTypeHoldsTheGuard()
    {
        GeneratorDriver driver = GenerateSelfContaining("""
            [CborSerializable, CborList] public partial record Self([CborOrder(0)] long Value, [CborOrder(1)] Self? Next) : CborRecord;
            """);
        AssertGuarded(GeneratedText(driver, "SelfContainingProbe.Self"), "SelfContainingProbe.Self");
    }

    [Fact]
    public void ListItemOfItsOwnTypeHoldsTheGuard()
    {
        GeneratorDriver driver = GenerateSelfContaining("""
            [CborSerializable, CborList] public partial record Bag([CborOrder(0)] List<Bag> Items) : CborRecord;
            """);
        AssertGuarded(GeneratedText(driver, "SelfContainingProbe.Bag"), "SelfContainingProbe.Bag");
    }

    [Fact]
    public void DictionaryValueOfItsOwnTypeHoldsTheGuard()
    {
        GeneratorDriver driver = GenerateSelfContaining("""
            [CborSerializable, CborList] public partial record Dict([CborOrder(0)] Dictionary<int, Dict> Items) : CborRecord;
            """);
        AssertGuarded(GeneratedText(driver, "SelfContainingProbe.Dict"), "SelfContainingProbe.Dict");
    }

    [Fact]
    public void NullableFieldOfTheUnionTypeHoldsTheGuardOnTheUnion()
    {
        GeneratorDriver driver = GenerateSelfContaining("""
            [CborSerializable, CborUnion] public partial interface IMaybe : ICborType;
            [CborSerializable, CborConstr(0)] public partial record Some([CborOrder(0)] IMaybe? Rest) : CborRecord, IMaybe;
            [CborSerializable, CborConstr(1)] public partial record Stop([CborOrder(0)] int Code) : CborRecord, IMaybe;
            """);
        AssertGuarded(GeneratedText(driver, "SelfContainingProbe.IMaybe"), "SelfContainingProbe.IMaybe");
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.Some"));
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.Stop"));
    }

    [Fact]
    public void GenericUnionThatSpellsItsParameterTheSameHoldsTheGuard()
    {
        GeneratorDriver driver = GenerateSelfContaining("""
            [CborSerializable, CborUnion] public partial interface IGenChain<T> : ICborType;
            [CborSerializable, CborConstr(0)] public partial record GenLink<T>([CborOrder(0)] IGenChain<T> Next) : CborRecord, IGenChain<T>;
            [CborSerializable, CborConstr(1)] public partial record GenEnd<T>() : CborRecord, IGenChain<T>;
            """);
        AssertGuarded(GeneratedText(driver, "SelfContainingProbe.IGenChain`T`"), "SelfContainingProbe.IGenChain<T>");
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.GenLink`T`"));
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.GenEnd`T`"));
    }

    [Fact]
    public void AbstractRecordUnionWhoseCaseHoldsItHoldsTheGuard()
    {
        GeneratorDriver driver = GenerateSelfContaining("""
            [CborSerializable, CborUnion] public abstract partial record Tree : CborRecord;
            [CborSerializable, CborConstr(0)] public partial record Leaf() : Tree;
            [CborSerializable, CborConstr(1)] public partial record Node([CborOrder(0)] Tree Left, [CborOrder(1)] Tree Right) : Tree;
            """);
        AssertGuarded(GeneratedText(driver, "SelfContainingProbe.Tree"), "SelfContainingProbe.Tree");
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.Leaf"));
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.Node"));
    }

    // Each case reads the other directly through its hint, so the cycle never enters the union's Read: the classes hold the guard.
    [Fact]
    public void ClassesThatHoldEachOtherThroughHintedFieldsHoldTheGuard()
    {
        GeneratorDriver driver = GenerateSelfContaining("""
            [CborSerializable, CborUnion] public partial interface IHinted : ICborType;
            [CborSerializable, CborConstr(0)] public partial record HintA(
                [CborOrder(0)] int Kind, [CborOrder(1), CborUnionHint("Kind", 0, typeof(HintB))] IHinted Item) : CborRecord, IHinted;
            [CborSerializable, CborConstr(1)] public partial record HintB(
                [CborOrder(0)] int Kind, [CborOrder(1), CborUnionHint("Kind", 0, typeof(HintA))] IHinted Item) : CborRecord, IHinted;
            """);
        AssertGuarded(GeneratedText(driver, "SelfContainingProbe.HintA"), "SelfContainingProbe.HintA");
        AssertGuarded(GeneratedText(driver, "SelfContainingProbe.HintB"), "SelfContainingProbe.HintB");
    }

    // A union told apart by shape adds the level of a nested error in the filter of its handler, not in a new exception.
    [Fact]
    public void ShapeUnionHandlerAddsItsLevelInAFilter()
    {
        GeneratorDriver driver = GenerateSelfContaining("""
            [CborSerializable, CborUnion] public partial interface IShape : ICborType;
            [CborSerializable, CborList] public partial record ShapeEnd([CborOrder(0)] long Value, [CborOrder(1)] string Name) : CborRecord, IShape;
            [CborSerializable, CborList] public partial record ShapeLink([CborOrder(0)] long Value, [CborOrder(1)] IShape Next) : CborRecord, IShape;
            """);
        string generated = GeneratedText(driver, "SelfContainingProbe.IShape");
        Assert.Contains("when (CborError.ShouldWrap(error, \"SelfContainingProbe.IShape\"))", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("when (error is CborDecodeException or", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void BlueprintTreeUnionHoldsTheGuard()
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
            .RunGenerators(CreateCompilation("SelfContainingBlueprintProbe", ""), cancellationToken: CancellationToken.None).GetRunResult();
        Assert.Empty(result.Diagnostics);
        GeneratedSourceResult union = Assert.Single(Assert.Single(result.Results).GeneratedSources,
            static generated => generated.HintName.EndsWith(".ITree" + suffix, StringComparison.Ordinal));
        AssertGuarded(union.SourceText.ToString(), "global::" + union.HintName[..^suffix.Length]);
    }

    [Fact]
    public void UnionThatHoldsItOnlyThroughACborListHasNoGuard()
    {
        GeneratorDriver driver = GenerateSelfContaining("""
            [CborSerializable, CborUnion] public partial interface IScript : ICborType;
            [CborSerializable, CborConstr(0)] public partial record AllOf([CborOrder(0)] CborList<IScript> Scripts) : CborRecord, IScript;
            [CborSerializable, CborConstr(1)] public partial record Pub([CborOrder(0)] int Key) : CborRecord, IScript;
            """);
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.IScript"));
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.AllOf"));
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.Pub"));
    }

    [Fact]
    public void ClassWithAFieldOfAnUnrelatedUnionHasNoGuard()
    {
        GeneratorDriver driver = GenerateSelfContaining("""
            [CborSerializable, CborUnion] public partial interface IOther : ICborType;
            [CborSerializable, CborConstr(0)] public partial record Plain([CborOrder(0)] int Key) : CborRecord, IOther;
            [CborSerializable, CborConstr(1)] public partial record Flat([CborOrder(0)] long Key) : CborRecord, IOther;
            [CborSerializable, CborConstr(0)] public partial record Holder([CborOrder(0)] IOther Item) : CborRecord;
            """);
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.IOther"));
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.Holder"));
    }

    [Fact]
    public void RecordStructCaseWithAMemberOfItsUnionTypeHasNoGuard()
    {
        GeneratorDriver driver = GenerateSelfContaining("""
            [CborSerializable, CborUnion] public partial interface ILazy : ICborType;
            [CborSerializable, CborConstr(0)] public readonly partial record struct LazyNode : ILazy { [CborOrder(0)] public partial ILazy Inner { get; } }
            [CborSerializable, CborConstr(1)] public readonly partial record struct LazyEnd : ILazy { }
            """);
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.ILazy"));
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.LazyNode"));
    }

    [Fact]
    public void UnionWithAHandWrittenReaderHasNoGuard()
    {
        GeneratorDriver driver = GenerateSelfContaining("""
            [CborSerializable, CborUnion] public partial interface IManual : ICborType
            {
                static IManual Read(ReadOnlyMemory<byte> data, out int bytesConsumed) => throw new NotImplementedException();
            }
            [CborSerializable, CborConstr(0)] public partial record ManualNode([CborOrder(0)] IManual? Inner) : CborRecord, IManual;
            """);
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.IManual"));
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.ManualNode"));
    }

    [Fact]
    public void StructWithAHintedMemberHasNoGuard()
    {
        GeneratorDriver driver = GenerateSelfContaining("""
            [CborSerializable, CborList] public readonly partial record struct Value : ICborType
            {
                [CborOrder(0)] public partial int Kind { get; }
                [CborOrder(1), CborUnionHint("Kind", 0, typeof(Number))] public partial IValue Item { get; }
            }
            [CborSerializable, CborUnion] public partial interface IValue : ICborType;
            [CborSerializable] public readonly partial record struct Number : IValue { public partial int Item { get; } }
            """);
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.Value"));
        AssertUnguarded(GeneratedText(driver, "SelfContainingProbe.IValue"));
    }

    private static GeneratorDriver GenerateSelfContaining(string declarations)
    {
        GeneratorDriver driver = CreateDriver().RunGeneratorsAndUpdateCompilation(
            CreateCompilation("SelfContainingProbe", Usings + "\n" + declarations), out Compilation output, out _);
        string[] errors = [.. output.GetDiagnostics().Concat(driver.GetRunResult().Diagnostics).Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(static diagnostic => diagnostic.ToString())];
        Assert.True(errors.Length == 0, string.Join('\n', errors));
        return driver;
    }

    // The first statement of each two-parameter method of that name when it is that check, as normalised text.
    private static string[] Guards(string generated, string method) =>
    [
        .. CSharpSyntaxTree.ParseText(generated, ParseOptions).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Where(declaration => declaration.Identifier.Text == method && declaration.ParameterList.Parameters.Count == 2
                && declaration.Body?.Statements.FirstOrDefault() is IfStatementSyntax { Condition: InvocationExpressionSyntax check }
                && check.ToString().EndsWith("CborFreshStackWire.ShouldHop()", StringComparison.Ordinal))
            .Select(declaration => declaration.Body!.Statements[0].NormalizeWhitespace().ToFullString()),
    ];

    private static void AssertGuarded(string generated, string fullName)
    {
        Assert.Contains($"global::Chrysalis.Codec.Serialization.CborFreshStackWire.Read<{fullName}>(Read, data, out bytesConsumed)",
            Assert.Single(Guards(generated, "Read")), StringComparison.Ordinal);
        string write = Assert.Single(Guards(generated, "Write"));
        Assert.Contains($"global::Chrysalis.Codec.Serialization.CborFreshStackWire.Write<{fullName}>(Write, output, data)", write, StringComparison.Ordinal);
        Assert.Contains("return;", write, StringComparison.Ordinal);
    }

    private static void AssertUnguarded(string generated)
    {
        Assert.Empty(Guards(generated, "Read"));
        Assert.Empty(Guards(generated, "Write"));
    }
}
