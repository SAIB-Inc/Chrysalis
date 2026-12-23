using Chrysalis.Codec.Serialization;
using System.Globalization;
using System.Reflection;
using System.Text;
using Chrysalis.Codec.CodeGen;
using Chrysalis.Codec.Serialization.Attributes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    private const int Iterations = 64;
    internal static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);
    internal static readonly MetadataReference[] References = CreateReferences();

    [Fact]
    public Task HashSnapshot() => VerifySource("""
        [CborHash(32)] public readonly partial struct Sample32;
        [CborHash(28)] public readonly partial struct Sample28;
        """);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task ConcurrentCompilations_KeepUnionProbeRegistryIsolated(int run)
    {
        string suffix = run.ToString(CultureInfo.InvariantCulture);
        CSharpCompilation left = CreateCompilation("GeneratorIsolationLeft" + suffix);
        CSharpCompilation right = CreateCompilation("GeneratorIsolationRight" + suffix);

        // Warm both compilations serially and establish the exact expected reader for each.
        string expectedLeft = GenerateUnionReader(left);
        string expectedRight = GenerateUnionReader(right);
        Assert.Contains("_ResolveIdx2", expectedLeft, StringComparison.Ordinal);
        Assert.Contains("_ResolveIdx2", expectedRight, StringComparison.Ordinal);

        // Dedicated workers and a per-iteration rendezvous exercise two independent compiler
        // invocations sharing one generator assembly, just as the compiler server does.
        using Barrier rendezvous = new(2);
        Task<string[]> leftTask = Task.Factory.StartNew(
            () => GenerateRepeatedly(left, rendezvous), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Task<string[]> rightTask = Task.Factory.StartNew(
            () => GenerateRepeatedly(right, rendezvous), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        string[][] actual = await Task.WhenAll(leftTask, rightTask);

        Assert.All(actual[0], source => Assert.Equal(expectedLeft, source));
        Assert.All(actual[1], source => Assert.Equal(expectedRight, source));
    }

    [Fact]
    public void ConsumerLedgerTextLookalikeDoesNotChangeReader()
    {
        const string source = """
            global using System;
            global using System.Collections.Generic;
            global using System.Linq;
            using Chrysalis.Codec.Serialization;
            namespace Chrysalis.Codec.Serialization.Attributes;
            internal sealed class CborLedgerTextAttribute : Attribute;
            [CborSerializable, CborList]
            public readonly partial record struct Probe : ICborType
            {
                [CborOrder(0), CborLedgerText] public partial string Value { get; }
            }
            """;
        CSharpCompilation compilation = CreateCompilation("ConsumerLedgerText", source);
        GeneratorDriver driver = CreateDriver().RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out _, cancellationToken: CancellationToken.None);
        GeneratorDriverRunResult result = driver.GetRunResult();
        Assert.Empty(result.Diagnostics);
        Assert.DoesNotContain("LedgerText.Skip", result.Results.Single().GeneratedSources.Single(
            generated => generated.HintName.EndsWith(".Probe.Serializer.g.cs", StringComparison.Ordinal)).SourceText.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(output.GetDiagnostics(cancellationToken: CancellationToken.None), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("CborList")]
    [InlineData("CborConstr(0)")]
    public void LazyListReaderValidatesCapturedValue(string encoding)
    {
        string source = $$"""
            global using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            namespace ValidatorProbe;
            [CborSerializable, {{encoding}}]
            public readonly partial record struct Checked : ICborType
            {
                [CborOrder(0)] public partial int Value { get; }
            }
            public readonly struct Validator : ICborValidator<Checked>
            {
                public bool Validate(Checked value) => value.Value >= 0;
            }
            """;
        CSharpCompilation compilation = CreateCompilation("ValidatorProbe", source);
        GeneratorDriver driver = CreateDriver();
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out _, cancellationToken: CancellationToken.None);
        GeneratorDriverRunResult result = driver.GetRunResult();
        Assert.Empty(result.Diagnostics);
        string generated = result.Results.Single().GeneratedSources.Single(source =>
            source.HintName == "ValidatorProbe.Checked.Serializer.g.cs").SourceText.ToString();
        Assert.Contains("if (!validator.Validate(result))", generated, StringComparison.Ordinal);
        Assert.Contains("return result;", generated, StringComparison.Ordinal);
        using MemoryStream assemblyBytes = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = output.Emit(assemblyBytes, cancellationToken: CancellationToken.None);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        Assembly assembly = Assembly.Load(assemblyBytes.ToArray());
        Type type = assembly.GetType("ValidatorProbe.Checked", throwOnError: true)!;
        MethodInfo read = type.GetMethod("Read", [typeof(ReadOnlyMemory<byte>)])!;
        string prefix = encoding == "CborList" ? "" : "d879";
        _ = read.Invoke(null, [new ReadOnlyMemory<byte>(Convert.FromHexString(prefix + "8100"))]);
        TargetInvocationException exception = Assert.Throws<TargetInvocationException>(() =>
            read.Invoke(null, [new ReadOnlyMemory<byte>(Convert.FromHexString(prefix + "8120"))]));
        Assert.Equal("validation failed", Assert.IsType<CborValidationException>(exception.InnerException).Actual);
    }

    private static string[] GenerateRepeatedly(CSharpCompilation compilation, Barrier rendezvous)
    {
        string[] result = new string[Iterations];
        for (int i = 0; i < result.Length; i++)
        {
            if (!rendezvous.SignalAndWait(TimeSpan.FromSeconds(30)))
            {
                throw new TimeoutException("The other generator worker did not reach the rendezvous.");
            }
            result[i] = GenerateUnionReader(compilation);
        }
        return result;
    }

    [Theory]
    [InlineData("Chrysalis.Network")]
    [InlineData("Chrysalis.Codec")]
    public void NetworkAssemblyAndUnionNamesDoNotEnableTrials(string assemblyName)
    {
        const string source = """
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            namespace Chrysalis.Network.Cbor.Handshake
            {
                [CborSerializable, CborUnion] public partial interface HandshakeMessage : ICborType;
                [CborSerializable, CborUnion] public partial interface VersionTable : ICborType;
                [CborSerializable, CborUnion] public partial interface Fake : ICborType;
            }
            namespace Chrysalis.Network.Cbor.ChainSync
            {
                [CborSerializable, CborUnion] public partial interface INetworkBlockHeader : ICborType;
            }
            namespace Chrysalis.Network.Cbor.LocalStateQuery
            {
                [CborSerializable, CborUnion] public partial interface IQueryReq : ICborType;
            }
            """;
        GeneratorDriverRunResult result = CreateDriver().RunGenerators(CreateCompilation(assemblyName, source), cancellationToken: CancellationToken.None).GetRunResult();
        Assert.Equal(5, result.Diagnostics.Count(diagnostic => diagnostic.Id == "CHCB001" && diagnostic.Location.IsInSource));
        Assert.DoesNotContain(result.Results.Single().GeneratedSources, file =>
            file.SourceText.ToString().Contains("BeginReadTrial", StringComparison.Ordinal));
    }

    [Fact]
    public void DeclaredUnionReaderInAnotherPartialKeepsConvenienceReadAndWriter()
    {
        const string source = """
            global using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            namespace ReaderProbe;
            [CborSerializable, CborUnion] public partial interface IValue : ICborType;
            [CborSerializable, CborList] public partial record First([CborOrder(0)] int Value) : Chrysalis.Codec.Types.CborRecord, IValue;
            [CborSerializable, CborList] public partial record Second([CborOrder(0)] int Value) : Chrysalis.Codec.Types.CborRecord, IValue;
            """;
        const string partial = """
            namespace ReaderProbe;
            using Bytes = global::System.ReadOnlyMemory<byte>;
            public partial interface IValue
            {
                static IValue Read(Bytes input, out int count) => Second.Read(input, out count);
            }
            """;
        CSharpCompilation compilation = CreateCompilation("ReaderProbe", source)
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(partial, ParseOptions, "Read.cs", cancellationToken: CancellationToken.None));
        GeneratorDriverRunResult result = CreateDriver().RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out _, cancellationToken: CancellationToken.None).GetRunResult();
        Assert.Empty(result.Diagnostics);
        using MemoryStream assemblyBytes = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = output.Emit(assemblyBytes, cancellationToken: CancellationToken.None);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        Type type = Assembly.Load(assemblyBytes.ToArray()).GetType("ReaderProbe.IValue", throwOnError: true)!;
        MethodInfo read = type.GetMethod("Read", [typeof(ReadOnlyMemory<byte>)])!;
        Assert.Equal("ReaderProbe.Second", read.Invoke(null, [new ReadOnlyMemory<byte>([0x81, 0x01])])?.GetType().FullName);
        Assert.NotNull(type.GetMethod("Write", BindingFlags.Public | BindingFlags.Static));
    }

    [Theory]
    [InlineData("public static IValue Read(ReadOnlyMemory<byte> data, Era era) => First.Read(data);")]
    [InlineData("public static IValue Read(ReadOnlyMemory<byte> data, int era) => First.Read(data);")]
    [InlineData("public static IValue Read(string hex) => First.Read(Convert.FromHexString(hex));")]
    [InlineData("public void Read(int value) { }")]
    public void UnrelatedReadOverloadDoesNotSuppressGeneratedReader(string method)
    {
        string source = $$"""
            global using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            namespace ReaderProbe;
            public enum Era { One }
            [CborSerializable, CborUnion] public partial interface IValue : ICborType
            {
                {{method}}
            }
            [CborSerializable, CborList] public partial record First([CborOrder(0)] int Value) : Chrysalis.Codec.Types.CborRecord, IValue;
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("ContextualReaderProbe", source), out Compilation output, out _, cancellationToken: CancellationToken.None).GetRunResult();
        Assert.Empty(result.Diagnostics);
        Assert.DoesNotContain(output.GetDiagnostics(cancellationToken: CancellationToken.None), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("public static object Read(ReadOnlyMemory<byte> data, out int count) => throw new NotImplementedException();")]
    [InlineData("public static IValue Read(ReadOnlySpan<byte> data, out int count) => throw new NotImplementedException();")]
    [InlineData("public static IValue Read(ReadOnlyMemory<byte> data, ref int count) => throw new NotImplementedException();")]
    [InlineData("public static IValue Read(ReadOnlyMemory<byte> data, out long count) => throw new NotImplementedException();")]
    [InlineData("public static IValue Read(ReadOnlyMemory<byte> data, long count) => throw new NotImplementedException();")]
    [InlineData("public static IValue Read(ReadOnlyMemory<byte> data, uint count) => throw new NotImplementedException();")]
    [InlineData("public static IValue Read(out int count, ReadOnlyMemory<byte> data) => throw new NotImplementedException();")]
    [InlineData("public static IValue Read(in ReadOnlyMemory<byte> data, Era era) => throw new NotImplementedException();")]
    [InlineData("public static IValue Read(ref ReadOnlyMemory<byte> data, out int count) => throw new NotImplementedException();")]
    [InlineData("public static IValue? Read(ReadOnlyMemory<byte> data, out int count) => throw new NotImplementedException();")]
    [InlineData("public static IValue Read(ReadOnlyMemory<byte> data) => throw new NotImplementedException(); public static IValue Read(ReadOnlyMemory<byte> data, out int count) => throw new NotImplementedException();")]
    [InlineData("public static IValue Read(ReadOnlyMemory<byte> data, out int count) => throw new NotImplementedException(); public static IValue Read(ReadOnlyMemory<byte> data) => throw new NotImplementedException();")]
    [InlineData("public IValue Read(ReadOnlyMemory<byte> data, out int count) => throw new NotImplementedException();")]
    [InlineData("private static IValue Read(ReadOnlyMemory<byte> data, out int count) => throw new NotImplementedException();")]
    [InlineData("public static IValue Read<T>(ReadOnlyMemory<byte> data, out int count) => throw new NotImplementedException();")]
    [InlineData("public static ref IValue Read(ReadOnlyMemory<byte> data, out int count) => throw new NotImplementedException();")]
    [InlineData("public static abstract IValue Read(ReadOnlyMemory<byte> data, out int count);")]
    [InlineData("public static IValue Read(ReadOnlyMemory<byte> data) => throw new NotImplementedException();")]
    public void UnionReaderNearMissHasASourceDiagnostic(string method)
    {
        string source = $$"""
            #nullable enable
            global using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            namespace ReaderProbe;
            public enum Era { One }
            [CborSerializable, CborUnion] public partial interface IValue : ICborType { {{method}} }
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("ReaderProbe", source), out Compilation output, out _, cancellationToken: CancellationToken.None).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "CHCB003");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.DoesNotContain(output.GetDiagnostics(cancellationToken: CancellationToken.None), reported => reported.Id == "CS0111");
        Assert.Contains("Read(ReadOnlyMemory<byte>, out int)", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ClosedDiscoveryRequiresEveryDirectCborCase(bool closed, bool annotated)
    {
        SyntaxTree root = ParseIncremental("a.cs", $$"""
            [CborSerializable, CborUnion] public {{(closed ? "closed" : "abstract")}} partial record Root : CborRecord;
            [CborSerializable, CborList] public partial record First() : Root;
            """);
        SyntaxTree leaf = ParseIncremental("b.cs", (annotated ? "[CborSerializable, CborList] " : "") +
            "public partial record Second([CborOrder(0)] int Value) : Root;", includeGlobals: false);
        CSharpCompilation input = IncrementalCompilation("ClosedCaseProbe", root, leaf);
        if (closed)
        {
            ClosedDerivedTypeInfo info = input.GetTypeByMetadataName("Root")!.GetClosedDerivedTypeInfo(CancellationToken.None);
            Assert.True(info.IsComplete);
            Assert.Contains(info.ClosedDerivedTypes, type => type.Name == "Second");
        }

        GeneratorDriver driver = CreateDriver().RunGeneratorsAndUpdateCompilation(input, out Compilation output, out _, cancellationToken: CancellationToken.None);
        GeneratorDriverRunResult result = driver.GetRunResult();
        if (closed && !annotated)
        {
            Assert.Contains("Second", ClosedDiscoveryFailure(driver, root), StringComparison.Ordinal);
            return;
        }

        Assert.Empty(result.Diagnostics);
        Assert.Empty(output.GetDiagnostics(CancellationToken.None).Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        string generated = GeneratedText(driver, "Root");
        int first = generated.IndexOf("First.Read", StringComparison.Ordinal);
        int second = generated.IndexOf("Second.Read", StringComparison.Ordinal);
        Assert.True(first >= 0 && (annotated ? second > first : second < 0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosedDiscoveryRequiresCaseCodec(bool hasCodec)
    {
        SyntaxTree root = ParseIncremental("a.cs", """
            [CborSerializable, CborUnion] public closed partial record Root : CborRecord;
            [CborSerializable, CborList] public partial record Witness() : CborRecord;
            """);
        const string Codec = """
            public new static Leaf Read(ReadOnlyMemory<byte> data, out int consumed) => throw new NotSupportedException();
            public static void Write(System.Buffers.IBufferWriter<byte> writer, Leaf value) => throw new NotSupportedException();
            """;
        SyntaxTree leaf = ParseIncremental("b.cs", $$"""
            [CborSerializable] public partial record Leaf : Root { {{(hasCodec ? Codec : "")}} }
            """, includeGlobals: false);
        GeneratorDriver driver = CreateDriver().RunGeneratorsAndUpdateCompilation(IncrementalCompilation("ClosedCodecProbe", root, leaf), out Compilation output, out _, cancellationToken: CancellationToken.None);
        Assert.Contains("global::Witness", RegistrationText(driver), StringComparison.Ordinal);
        if (!hasCodec)
        {
            Assert.Contains("Leaf", ClosedDiscoveryFailure(driver, root), StringComparison.Ordinal);
            return;
        }
        Assert.Empty(driver.GetRunResult().Diagnostics);
        Assert.Empty(output.GetDiagnostics(CancellationToken.None).Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Contains("global::Root", RegistrationText(driver), StringComparison.Ordinal);
    }

    [Fact]
    public void IncompleteClosedDiscoveryBlocksEmission()
    {
        SyntaxTree root = ParseIncremental("a.cs", """
            [CborSerializable, CborUnion] public closed partial record Root<T> : CborRecord;
            [CborSerializable, CborList] public partial record Known<T>() : Root<T>;
            [CborSerializable, CborList] public partial record Witness() : CborRecord;
            public record Consumer(Root<int> Value);
            """);
        SyntaxTree leaf = ParseIncremental("b.cs", "public record Leaf<T> : Root<Missing<T>>;", includeGlobals: false);
        CSharpCompilation input = IncrementalCompilation("IncompleteCaseProbe", root, leaf);
        Assert.False(input.GetTypeByMetadataName("Root`1")!.GetClosedDerivedTypeInfo(CancellationToken.None).IsComplete);
        Diagnostic recovery = Assert.Single(input.GetDiagnostics(CancellationToken.None).Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal("CS0246", recovery.Id);
        Assert.Equal(DiagnosticSeverity.Error, recovery.Severity);
        Assert.Same(leaf, recovery.Location.SourceTree);
        Assert.Equal("Missing<T>", leaf.GetText(TestContext.Current.CancellationToken).ToString(recovery.Location.SourceSpan));
        GeneratorDriver driver = CreateDriver().RunGenerators(input, cancellationToken: CancellationToken.None);
        Assert.Contains("incomplete", ClosedDiscoveryFailure(driver, root), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("global::Witness", RegistrationText(driver), StringComparison.Ordinal);
    }

    private static string ClosedDiscoveryFailure(GeneratorDriver driver, SyntaxTree root)
    {
        GeneratorDriverRunResult result = driver.GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(("CHCB010", DiagnosticSeverity.Error), (diagnostic.Id, diagnostic.Severity));
        Assert.Same(root, diagnostic.Location.SourceTree);
        Assert.Equal("Root", root.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        Assert.DoesNotContain(result.Results.Single().GeneratedSources, source => source.HintName.StartsWith("Root", StringComparison.Ordinal));
        Assert.DoesNotContain("global::Root", RegistrationText(driver), StringComparison.Ordinal);
        return diagnostic.GetMessage(CultureInfo.InvariantCulture);
    }

    [Theory]
    [InlineData("Point", "OriginPoint => 0", "SpecificPoint")]
    [InlineData("QueryReq", "null => -1, BaseQuery => 0, GlobalQuery => 1, UtxoByAddressQuery => 2", "UtxoByTxInQuery")]
    public void MetadataSwitchesAreExhaustiveOnlyWithAllCases(string type, string arms, string missing)
    {
        string Consumer(string cases) => $$"""
            using Chrysalis.Network.Cbor.Common;
            using Chrysalis.Network.Cbor.ChainSync;
            using Chrysalis.Network.Cbor.LocalStateQuery;
            public static class Consumer { public static int Kind({{type}} value) => value switch { {{cases}} }; }
            """;
        Assert.Empty(NetworkConsumerDiagnostics(Consumer($"{arms}, {missing} => 42")));
        Diagnostic warning = Assert.Single(NetworkConsumerDiagnostics(Consumer(arms)));
        Assert.Equal("CS8509", warning.Id);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal("switch", warning.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(warning.Location.SourceSpan));
        Assert.Contains(missing, warning.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void MetadataKeepsOpenLeafDerivationAndCompilesMigrationExamples()
    {
        Diagnostic direct = Assert.Single(NetworkConsumerDiagnostics("using Chrysalis.Network.Cbor.Common; public record Direct : Point;"));
        Assert.Equal("CS9382", direct.Id);
        Assert.Equal(DiagnosticSeverity.Error, direct.Severity);
        Assert.Empty(NetworkConsumerDiagnostics("""
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Types;
            using Chrysalis.Network.Cbor.ChainSync;
            using Chrysalis.Network.Cbor.Common;
            using Chrysalis.Network.Cbor.LocalStateQuery;
            public record CustomOrigin : OriginPoint;
            public static class Consumer
            {
                public static bool IsIndefinite<T>(T value) where T : ICborType => value.IsIndefinite;
                public static bool Header(N2NBlockHeader header) => IsIndefinite(header.Header);
                public static int Selector(QueryReq query) => query is BaseQuery b ? b.Query : -1;
                public static Point At(ulong slot, string hex) => Point.Specific(slot, BlockHash.Parse(hex));
                public static Point At(ulong slot, System.ReadOnlyMemory<byte> bytes) => Point.Specific(slot, new BlockHash(bytes.Span));
                public static bool PresentEmpty() { QueryReq? inner = default(QueryReq); return inner.HasValue; }
            }
            """));
    }

    private static Diagnostic[] NetworkConsumerDiagnostics(string source) => [.. CreateCompilation("NetworkConsumer", source)
        .AddReferences(MetadataReference.CreateFromFile(typeof(Network.Cbor.Common.Point).Assembly.Location))
        .GetDiagnostics(CancellationToken.None).Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)];


    [Theory]
    [InlineData("Some<byte[]>")]
    [InlineData("CborList<ReadOnlyMemory<byte>>")]
    public void PlutusDataBytesInAGenericTypeHaveAWarning(string field)
    {
        string source = $$"""
            global using System;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            using Chrysalis.Codec.Types.Plutus;
            namespace BytesProbe;
            [PlutusData(0)] public partial record Datum([CborOrder(0)] {{field}} Owner) : CborRecord;
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("BytesProbe", source), out _, out _, cancellationToken: CancellationToken.None).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "CHCB004");
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.Contains("'Owner'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A constructor field that Plutus data cannot hold is an error; the same field in a list type is not.
    [Theory]
    [InlineData("PlutusData(0)", "byte[]? Owner", "CHCB012", "use CborOption<T>")]
    [InlineData("PlutusData(0)", "ulong? Owner", "CHCB012", "use CborOption<T>")]
    [InlineData("CborSerializable, CborConstr(0)", "[CborNullable] PlutusBoundedBytes Owner", "CHCB012", "use CborOption<T>")]
    [InlineData("PlutusData(0)", "bool Owner", "CHCB013", "use PlutusBool")]
    [InlineData("PlutusData(0)", "string Owner", "CHCB013", "use PlutusBool")]
    [InlineData("PlutusData(0)", "float Owner", "CHCB013", "use PlutusBool")]
    [InlineData("PlutusData(0)", "double Owner", "CHCB013", "use PlutusBool")]
    [InlineData("CborSerializable, CborConstr(0)", "decimal Owner", "CHCB013", "use PlutusBool")]
    [InlineData("PlutusData(0)", "List<string> Owner", "CHCB013", "use PlutusBool")]
    public void ConstructorFieldThatPlutusDataCannotHoldIsAnError(string attributes, string field, string id, string advice)
    {
        string source = $$"""
            #nullable enable
            global using System;
            global using System.Collections.Generic;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            using Chrysalis.Codec.Types.Cardano.Core.Common;
            namespace ConstrFieldProbe;
            [{{attributes}}] public partial record Datum([CborOrder(0)] {{field}}, [CborOrder(1)] ulong Amount) : CborRecord;
            [CborSerializable, CborList] public partial record Listed([CborOrder(0)] {{field}}, [CborOrder(1)] ulong Amount) : CborRecord;
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("ConstrFieldProbe", source), out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id is "CHCB012" or "CHCB013");
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        string message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("'Owner'", message, StringComparison.Ordinal);
        Assert.Contains(advice, message, StringComparison.Ordinal);
    }

    // A constructor without an index whose fields are not one list is an error; the one-list form PlutusConstr uses is not.
    [Theory]
    [InlineData("CborConstr")]
    [InlineData("CborConstr(-1)")]
    public void ConstructorWithoutAnIndexNeedsOneListField(string attribute)
    {
        string source = $$"""
            #nullable enable
            global using System;
            global using System.Collections.Generic;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            using Chrysalis.Codec.Types.Cardano.Core.Common;
            namespace IndexlessConstrProbe;
            [CborSerializable, {{attribute}}] public partial record Pair([CborOrder(0)] long A, [CborOrder(1)] long B) : CborRecord;
            [CborSerializable, {{attribute}}] public partial record AnyConstr([CborOrder(0)] CborList<PlutusData> Fields) : CborRecord;
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("IndexlessConstrProbe", source), out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "CHCB014");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.Contains("'global::IndexlessConstrProbe.Pair'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void NullableTypeParameterFieldCompiles() =>
        Assert.NotNull(CompileCollectionProbe(
            "TypeParameterNullProbe",
            "[CborSerializable, CborList] public partial record NullableBox<TValue>([CborOrder(0), CborNullable] TValue Value) : CborRecord;")
            .GetType("TypeParameterNullProbe.NullableBox`1"));

    [Theory]
    [InlineData("CborList", "int", false)]
    [InlineData("CborList", "int?", false)]
    [InlineData("CborList, CborIndex(0)", "int", false)]
    [InlineData("CborList", "int", true)]
    public void ReportsAmbiguityAndKeepsGeneratedOrderAcrossSyntaxTreeOrders(string shape, string type, bool trailingOptional)
    {
        const string imports = "using Chrysalis.Codec.Serialization; using Chrysalis.Codec.Serialization.Attributes; namespace Snapshot; ";
        SyntaxTree root = CSharpSyntaxTree.ParseText("global using System; global using System.Collections.Generic; global using System.Linq; " + imports + "[CborSerializable, CborUnion] public partial interface IAmbiguous : ICborType;", ParseOptions, "Root.cs", cancellationToken: CancellationToken.None);
        SyntaxTree first = CSharpSyntaxTree.ParseText(imports + "[CborSerializable, CborList] public readonly partial record struct A : IAmbiguous { [CborOrder(0)] public partial int Value { get; } }", ParseOptions, "A.cs", cancellationToken: CancellationToken.None);
        string tail = trailingOptional ? "[CborOrder(1)] public partial int? Tail { get; }" : "";
        SyntaxTree second = CSharpSyntaxTree.ParseText(imports + $$"""[CborSerializable, {{shape}}] public readonly partial record struct B : IAmbiguous { [CborOrder(0)] public partial {{type}} Value { get; } {{tail}} }""", ParseOptions, "B.cs", cancellationToken: CancellationToken.None);
        static string Generate(SyntaxTree[] trees)
        {
            CSharpCompilation compilation = CSharpCompilation.Create("Ambiguous", trees, References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            GeneratorDriverRunResult result = CreateDriver().RunGeneratorsAndUpdateCompilation(compilation, out Compilation generatedCompilation, out _).GetRunResult();
            Assert.DoesNotContain(generatedCompilation.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            Diagnostic report = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "CHCB002");
            Assert.Equal("Root.cs", report.Location.SourceTree?.FilePath);
            return result.Results.Single().GeneratedSources.Single(x => x.HintName == "Snapshot.IAmbiguous.Serializer.g.cs").SourceText.ToString();
        }

        string generated = Generate([root, first, second]);
        Assert.Equal(generated, Generate([second, root, first]));
        Assert.DoesNotContain("BeginReadTrial", generated, StringComparison.Ordinal);
    }

    private static string GenerateUnionReader(CSharpCompilation compilation)
    {
        GeneratorDriver driver = CreateDriver();
        GeneratorDriverRunResult result = driver.RunGenerators(compilation).GetRunResult();
        if (!result.Diagnostics.IsEmpty)
        {
            return string.Join(Environment.NewLine, result.Diagnostics);
        }
        string hintName = compilation.AssemblyName + ".ProbeResponse.Serializer.g.cs";
        return result.Results.Single().GeneratedSources.Single(source => source.HintName == hintName).SourceText.ToString();
    }

    private static CSharpCompilation CreateCompilation(string name)
    {
        StringBuilder padding = new();
        for (int i = 0; i < 8; i++)
        {
            _ = padding.Append("[CborSerializable, CborList] public partial record Padding")
                .Append(i.ToString(CultureInfo.InvariantCulture))
                .AppendLine("([CborOrder(0)] int Value);");
        }

        // The two variants have the same index, but bytes versus a generated list payload.
        // Padding widens the emission window after a registry is published without sleeps.
        string source = $$"""
            global using System;
            global using System.Collections.Generic;
            global using System.Linq;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            namespace {{name}};

            [CborSerializable, CborList]
            public partial record HeaderPayload([CborOrder(0)] int Value) : ICborType
            {
                public ReadOnlyMemory<byte> Raw { get; set; }
                public ulong ConstrIndex { get; set; }
                public bool IsIndefinite { get; set; }
            }

            {{padding}}

            [CborSerializable, CborUnion]
            public abstract partial record ProbeResponse : ICborType
            {
                public ReadOnlyMemory<byte> Raw { get; set; }
                public ulong ConstrIndex { get; set; }
                public bool IsIndefinite { get; set; }
            }

            [CborSerializable, CborList, CborIndex(2)]
            public partial record ForwardBytes(
                [CborOrder(0)] int Idx, [CborOrder(1)] ReadOnlyMemory<byte> Payload) : ProbeResponse;

            [CborSerializable, CborList, CborIndex(2)]
            public partial record ForwardArray(
                [CborOrder(0)] int Idx, [CborOrder(1)] HeaderPayload Payload) : ProbeResponse;
            """;
        return CreateCompilation(name, source);
    }

    internal static CSharpCompilation CreateCompilation(string name, string source) =>
        CSharpCompilation.Create(name,
            [CSharpSyntaxTree.ParseText(source, ParseOptions)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    internal static CSharpGeneratorDriver CreateDriver() => CSharpGeneratorDriver.Create(
        [new CborSerializerCodeGen().AsSourceGenerator()], parseOptions: ParseOptions);

    private static MetadataReference[] CreateReferences()
    {
        string platformAssemblies = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string
            ?? throw new InvalidOperationException("The test host did not provide its platform assemblies.");
        return [.. platformAssemblies.Split(Path.PathSeparator)
            .Append(typeof(CborSerializableAttribute).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))];
    }
}
