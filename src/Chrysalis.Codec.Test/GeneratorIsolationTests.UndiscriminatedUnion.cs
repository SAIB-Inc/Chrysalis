using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A union no reading can tell apart, here two map cases, has a Read that throws on every input: a warning at the union says what to do,
    // and a union that declares its own Read is not warned about.
    [Theory]
    [InlineData("", true)]
    [InlineData("{ public static Choice Read(ReadOnlyMemory<byte> data, out int bytesConsumed) => MapA.Read(data, out bytesConsumed); }", false)]
    public void UnionNoReadingCanTellApartIsAWarningUnlessItDeclaresRead(string body, bool warned)
    {
        ArgumentNullException.ThrowIfNull(body);
        string source = $$"""
            global using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            namespace UndiscriminatedProbe;
            [CborSerializable, CborMap]
            public readonly partial record struct MapA : ICborType { [CborProperty(1)] public partial int Value { get; } }
            [CborSerializable, CborMap]
            public readonly partial record struct MapB : ICborType { [CborProperty(2)] public partial int Value { get; } }
            [CborSerializable, CborUnion]
            public readonly partial union Choice(MapA, MapB) : ICborType{{(body.Length == 0 ? ";" : " " + body)}}
            """;
        GeneratorDriverRunResult result = CreateDriver().RunGenerators(
            CreateCompilation("UndiscriminatedProbe", source), cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        if (!warned)
        {
            Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Id == "CHCB001");
            return;
        }
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "CHCB001");
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.Equal("Choice", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        Assert.Contains("give the cases [CborTag] or [CborIndex], or declare Read(ReadOnlyMemory<byte>, out int) on the union", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
