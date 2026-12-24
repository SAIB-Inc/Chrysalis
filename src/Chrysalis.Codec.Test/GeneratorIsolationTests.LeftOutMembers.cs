using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A settable property the generator neither writes nor reads is named by a warning, one in the body of a positional record at the property
    // and one inherited from a base at the type; a computed property, a body property marked [CborOrder] and the members of CborRecord are not.
    [Theory]
    [InlineData("", "public long Note { get; set; }", "")]
    [InlineData("", "public long Note { get; init; }", "")]
    [InlineData("public long Note { get; set; }", "", " (inherited from 'LeftOutProbe.Base')")]
    public void LeftOutMemberIsAWarning(string baseMember, string ownMember, string inherited)
    {
        string source = $$"""
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace LeftOutProbe;
            public abstract record Base : CborRecord
            {
                {{baseMember}}
            }
            [CborSerializable, CborList]
            public partial record Probe([CborOrder(0)] long Amount) : Base
            {
                [CborOrder(1)] public long Extra { get; init; }
                public long Twice => Amount * 2;
                {{ownMember}}
            }
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("LeftOutProbe", source), out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "CHCB019");
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.Contains($"Property 'Note'{inherited} of 'LeftOutProbe.Probe' can be set", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("or, in a record, a computed property", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
