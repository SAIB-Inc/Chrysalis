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

    // A settable property in the body of a record without a parameter list is named too, at the property; a [CborList], [CborMap] or [CborConstr]
    // record or struct that declares settable properties but writes none of them would be written with no field, and fails with one error at its name that names them all.
    [Theory]
    [InlineData("record Datum : CborRecord", "[CborOrder(0)] public long Amount { get; init; }", "CHCB019", DiagnosticSeverity.Warning, "Note", "Property 'Note' of 'LeftOutProbe.Datum' can be set")]
    [InlineData("record Datum : CborRecord", "public long Amount { get; init; }", "CHCB028", DiagnosticSeverity.Error, "Datum", "Type 'LeftOutProbe.Datum' writes none of its settable properties ('Amount', 'Note')")]
    [InlineData("struct Datum", "public long Amount { get; set; }", "CHCB028", DiagnosticSeverity.Error, "Datum", "Type 'LeftOutProbe.Datum' writes none of its settable properties ('Amount', 'Note')")]
    public void RecordBodyPropertyLeftOutIsNamed(string type, string amount, string id, DiagnosticSeverity severity, string location, string message)
    {
        string source = $$"""
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace LeftOutProbe;
            [PlutusData(0)]
            public partial {{type}}
            {
                {{amount}}
                public long Note { get; init; }
            }
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("LeftOutProbe", source), out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id is "CHCB019" or "CHCB028");
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal(severity, diagnostic.Severity);
        Assert.Equal(location, diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        Assert.Contains(message, diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A type that declares no settable property, such as an empty case under a union base with a helper property, has no field of its own to lose:
    // the inherited property is a warning at the case, as for a case with fields, and no error; a case that also declares one fails with one error that names both.
    [Theory]
    [InlineData(";", "CHCB019", DiagnosticSeverity.Warning, "Property 'Label' (inherited from 'LeftOutProbe.MyRedeemer') of 'LeftOutProbe.Cancel' can be set")]
    [InlineData(" { public long Note { get; init; } }", "CHCB028", DiagnosticSeverity.Error, "Type 'LeftOutProbe.Cancel' writes none of its settable properties ('Note', 'Label' (inherited from 'LeftOutProbe.MyRedeemer'))")]
    public void CaseWithoutFieldsFailsOnlyForAPropertyOfItsOwn(string body, string id, DiagnosticSeverity severity, string message)
    {
        string source = $$"""
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace LeftOutProbe;
            [CborSerializable, CborUnion] public abstract partial record MyRedeemer : CborRecord { public string? Label { get; init; } }
            [PlutusData(1)] public partial record Cancel() : MyRedeemer{{body}}
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("LeftOutProbe", source), out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id is "CHCB019" or "CHCB028");
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal(severity, diagnostic.Severity);
        Assert.Contains(message, diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
