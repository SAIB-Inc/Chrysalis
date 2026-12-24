using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A map whose first member has no integer key is keyed by strings: a member there without a string key, one with no key or an integer key,
    // is refused, not written under the empty string; a map keyed by integers is not.
    [Theory]
    [InlineData("""[CborProperty("name")] string Name, long Amount""")]
    [InlineData("""[CborProperty("name")] string Name, [CborProperty(1)] long Amount""")]
    [InlineData("""long Amount, [CborProperty("name")] string Name""")]
    public void StringKeyedMapMemberWithoutAStringKeyIsAnError(string fields)
    {
        string source = $$"""
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace MapKeyProbe;
            [CborSerializable, CborMap]
            public partial record Numbered([CborProperty(0)] long First, [CborProperty(1)] long Second) : CborRecord;
            [CborSerializable, CborMap]
            public partial record Keys({{fields}}) : CborRecord;
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("MapKeyProbe", source), out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "CHCB021");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.Contains("Member 'Amount' of the string-keyed map 'MapKeyProbe.Keys'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
