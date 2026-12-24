using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A map whose first member has an integer key is keyed by integers: a member there without an integer key, one with no key or a string key,
    // is refused at the member, as its string-keyed twin is, not left to the generated code; a map whose every member has one is not.
    [Theory]
    [InlineData("""[CborProperty(0)] long First, long Amount""")]
    [InlineData("""[CborProperty(0)] long First, [CborProperty("amount")] long Amount""")]
    public void IntegerKeyedMapMemberWithoutAnIntegerKeyIsAnError(string fields)
    {
        string source = $$"""
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace IntMapKeyProbe;
            [CborSerializable, CborMap]
            public partial record Numbered([CborProperty(0)] long First, [CborProperty(1)] long Second) : CborRecord;
            [CborSerializable, CborMap]
            public partial record Keys({{fields}}) : CborRecord;
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("IntMapKeyProbe", source), out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "CHCB021");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.Contains("Member 'Amount' of the integer-keyed map 'IntMapKeyProbe.Keys' has no integer key", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
