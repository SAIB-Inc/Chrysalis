using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A [CborDefinite] size on a type with members that is not their count is refused, on a list, where it was written as the length,
    // and on a map, where it did nothing; the count itself is accepted.
    [Theory]
    [InlineData("CborList", "CborOrder", 3)]
    [InlineData("CborList", "CborOrder", 1)]
    [InlineData("CborMap", "CborProperty", 3)]
    public void DefiniteSizeThatIsNotTheMemberCountIsAnError(string shape, string key, int size)
    {
        string source = $$"""
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace DefiniteProbe;
            [CborSerializable, CborList, CborDefinite(2)]
            public partial record Counted([CborOrder(0)] long First, [CborOrder(1)] long Second) : CborRecord;
            [CborSerializable, {{shape}}, CborDefinite({{size}})]
            public partial record Sized([{{key}}(0)] long First, [{{key}}(1)] long Second) : CborRecord;
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("DefiniteProbe", source), out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "CHCB020");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.Contains($"'DefiniteProbe.Sized' has [CborDefinite({size})] but 2 members", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
