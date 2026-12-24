using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A signed and an unsigned integer case in one union overlap: a value of the signed case that is not negative reads back as the unsigned one,
    // which CHCB002 tells; a signed case beside a text case does not overlap.
    [Fact]
    public void SignedAndUnsignedCasesInOneUnionOverlap()
    {
        const string source = """
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            namespace IntegerOverlapProbe;
            [CborSerializable] public readonly partial record struct Negative : ICborType { public partial long Value { get; } }
            [CborSerializable] public readonly partial record struct Positive : ICborType { public partial ulong Value { get; } }
            [CborSerializable] public readonly partial record struct Text : ICborType { public partial string Value { get; } }
            [CborSerializable, CborUnion] public readonly partial union Number(Negative, Positive) : ICborType;
            [CborSerializable, CborUnion] public readonly partial union Labelled(Negative, Text) : ICborType;
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("IntegerOverlapProbe", source), out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "CHCB002");
        Assert.Equal(DiagnosticSeverity.Info, diagnostic.Severity);
        Assert.Contains("Union 'IntegerOverlapProbe.Number' has cases whose wire shapes overlap", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
