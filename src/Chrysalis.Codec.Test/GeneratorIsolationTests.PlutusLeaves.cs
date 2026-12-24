using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A leaf that Plutus data cannot hold is found inside a type argument too, and a field that can be null and holds one is
    // told by CHCB013, not by CHCB012, whose CborOption<T> would not hold it either; the same field in a list type is not refused.
    [Theory]
    [InlineData("CborOption<string> Owner", "string")]
    [InlineData("CborList<bool> Owner", "bool")]
    [InlineData("CborMap<long, string> Owner", "string")]
    [InlineData("Dictionary<long, CborOption<double>> Owner", "double")]
    [InlineData("string? Owner", "string")]
    public void ConstructorLeafInsideATypeArgumentIsAnError(string field, string leaf)
    {
        string source = $$"""
            #nullable enable
            global using System;
            global using System.Collections.Generic;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace LeafProbe;
            [PlutusData(0)] public partial record Datum([CborOrder(0)] {{field}}, [CborOrder(1)] ulong Amount) : CborRecord;
            [CborSerializable, CborList] public partial record Listed([CborOrder(0)] {{field}}, [CborOrder(1)] ulong Amount) : CborRecord;
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("LeafProbe", source), out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id is "CHCB012" or "CHCB013");
        Assert.Equal("CHCB013", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        string message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("'Owner'", message, StringComparison.Ordinal);
        Assert.Contains($"writes a {leaf},", message, StringComparison.Ordinal);
    }
}
