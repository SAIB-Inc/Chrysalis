using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A record struct that declares its members in a parameter list is refused at that list, and no code is generated for it to fail in;
    // a neighbour that declares them as partial properties, one with an empty parameter list and one whose parameter a partial property answers stay clean.
    [Fact]
    public void RecordStructWithAParameterListIsAnError()
    {
        const string source = """
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            namespace RecordStructProbe;
            [CborSerializable, CborList]
            public partial record struct Point(long X, long Y) : ICborType;
            [CborSerializable, CborList]
            public partial record struct Spot : ICborType
            {
                public partial long X { get; }
                public partial long Y { get; }
            }
            [CborSerializable, CborList]
            public partial record struct Place() : ICborType
            {
                public partial long X { get; }
            }
            [CborSerializable, CborList]
            public partial record struct Pair(long X) : ICborType
            {
                public partial long X { get; }
            }
            """;
        GeneratorDriverRunResult result = CreateDriver().RunGenerators(CreateCompilation("RecordStructProbe", source),
            cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CHCB023", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("(long X, long Y)", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        Assert.Contains("declare each member as `public partial T X { get; }`", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain(result.Results.Single().GeneratedSources, file => file.HintName == "RecordStructProbe.Point.Serializer.g.cs");
        Assert.Contains(result.Results.Single().GeneratedSources, file => file.HintName == "RecordStructProbe.Spot.Serializer.g.cs");
    }
}
