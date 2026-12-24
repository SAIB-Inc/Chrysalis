using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A type of two members with no shape attribute is refused by a diagnostic at the type, and the generator does not fail; a one-member wrapper is not refused.
    [Fact]
    public void TypeOfSeveralMembersWithoutAShapeIsAnError()
    {
        const string source = """
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace ShapeProbe;
            [CborSerializable] public partial record Wrapped(long Amount) : CborRecord;
            [CborSerializable] public partial record Shapeless(long Amount, long Fee) : CborRecord;
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("ShapeProbe", source), out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Id == "CS8785");
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "CHCB022");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.Contains("'ShapeProbe.Shapeless' has more than one member", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
