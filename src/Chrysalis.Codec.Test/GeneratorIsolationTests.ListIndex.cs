using System.Globalization;
using System.Reflection;
using Chrysalis.Codec.Serialization;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A [CborList] [CborIndex(n)] type read by itself refuses another index at that index, the lazy record struct and the eager record alike, in the words Write uses.
    [Theory]
    [InlineData("LazyListIndexProbe", "public readonly partial record struct Indexed : ICborType { [CborOrder(0)] public partial ulong Tag { get; } [CborOrder(1)] public partial int Value { get; } }")]
    [InlineData("EagerListIndexProbe", "public partial record Indexed([CborOrder(0)] int Tag, [CborOrder(1)] int Value) : CborRecord;")]
    public void AListWithAnIndexRefusesAnotherIndexAtRead(string name, string declaration)
    {
        Type type = CompileCollectionProbe(name, "[CborSerializable, CborList, CborIndex(1)]\n" + declaration).GetType(name + ".Indexed", throwOnError: true)!;
        MethodInfo read = type.GetMethod("Read", [typeof(ReadOnlyMemory<byte>)])!;
        _ = read.Invoke(null, [new ReadOnlyMemory<byte>(Convert.FromHexString("820102"))]);
        TargetInvocationException exception = Assert.Throws<TargetInvocationException>(() =>
            read.Invoke(null, [new ReadOnlyMemory<byte>(Convert.FromHexString("820202"))]));
        CborValidationException refusal = Assert.IsType<CborValidationException>(exception.InnerException);
        Assert.Equal(name + ".Indexed.Tag", refusal.TypePath);
        Assert.Equal("index 1", refusal.Expected);
        Assert.Equal("index 2", refusal.Actual);
        Assert.Equal(1, refusal.Offset);
    }

    // A [CborList] [CborIndex(n)] type whose first member cannot hold the index, or that has no member, is an error.
    [Theory]
    [InlineData("Named", "public partial record Named([CborOrder(0)] string Kind, [CborOrder(1)] int Value) : CborRecord;", "'Kind' is string")]
    [InlineData("Empty", "public partial record Empty : CborRecord;", "it has no member")]
    public void AFirstMemberThatCannotHoldTheIndexIsAnError(string name, string declaration, string detail)
    {
        string source = $$"""
            global using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace UnheldIndexProbe;
            [CborSerializable, CborList, CborIndex(1)]
            {{declaration}}
            """;
        GeneratorDriverRunResult result = CreateDriver().RunGenerators(CreateCompilation("UnheldIndexProbe", source),
            cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CHCB017", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.Contains($"The first member of 'UnheldIndexProbe.{name}' holds its [CborIndex(1)], but {detail},",
            diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
