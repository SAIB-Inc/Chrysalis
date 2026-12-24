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

    // A union's own [CborTag] is neither written nor read, and of two shape attributes one would give the wire form alone: both are refused at the type's name,
    // while an index-less [CborConstr] beside [CborUnion], as the blueprint generator writes it, is not.
    [Fact]
    public void UnionTagAndSecondShapeAreErrors()
    {
        const string source = """
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace ShapeAttributeProbe;
            [CborSerializable, CborUnion, CborTag(30)] public partial interface IMessage : ICborType;
            [CborSerializable, CborList] public partial record Ping(long X) : CborRecord, IMessage;
            [CborSerializable, CborConstr, CborUnion] public partial interface IAction : ICborType;
            [PlutusData(0), CborMap] public partial record Buy([CborProperty(0)] long Price) : CborRecord, IAction;
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("ShapeAttributeProbe", source), out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic[] refused = [.. result.Diagnostics.Where(diagnostic => diagnostic.Id is "CHCB029" or "CHCB030").OrderBy(diagnostic => diagnostic.Id, StringComparer.Ordinal)];
        Assert.Equal("CHCB029 IMessage, CHCB030 Buy", string.Join(", ", refused.Select(diagnostic =>
            $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}")));
        Assert.All(refused, diagnostic => Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
    }
}
