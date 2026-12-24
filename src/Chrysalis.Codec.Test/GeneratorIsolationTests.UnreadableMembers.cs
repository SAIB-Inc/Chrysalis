using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A map reads each key into one member: the second and each later member with a key that a member before it has is refused at the member,
    // for an integer key and a string key, while a map whose keys are unique is not.
    [Theory]
    [InlineData("[CborProperty(1)] long Amount, [CborProperty(1)] long Fee, [CborProperty(1)] long Tip", "Fee Tip", "1")]
    [InlineData("""[CborProperty("amount")] long Amount, [CborProperty("amount")] long Fee""", "Fee", "\"amount\"")]
    public void MapMembersWithOneKeyAreAnError(string fields, string members, string key)
    {
        string source = $$"""
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace SharedKeyProbe;
            [CborSerializable, CborMap]
            public partial record Unique([CborProperty(0)] long First, [CborProperty(1)] long Second) : CborRecord;
            [CborSerializable, CborMap]
            public partial record Shared({{fields}}) : CborRecord;
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("SharedKeyProbe", source), out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic[] shared = [.. result.Diagnostics.Where(diagnostic => diagnostic.Id == "CHCB024").OrderBy(diagnostic => diagnostic.Location.SourceSpan.Start)];
        Assert.Equal(members, string.Join(" ", shared.Select(diagnostic => diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan))));
        Assert.All(shared, diagnostic => Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
        Assert.All(shared, diagnostic => Assert.Contains($"of the map 'SharedKeyProbe.Shared' has the key {key}, which member 'Amount' has before it",
            diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    // An eager list or constructor reads its members in order, so a member read through its [CborUnionHint] before its discriminant is refused at the member;
    // a hint after its discriminant, a record struct's lazy reader with the hint first and a map are not.
    [Theory]
    [InlineData("CborList")]
    [InlineData("CborConstr(0)")]
    public void UnionHintBeforeItsDiscriminantIsAnError(string shape)
    {
        string source = $$"""
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace EarlyHintProbe;
            [CborSerializable, CborUnion] public partial interface IShape : ICborType;
            [CborSerializable, CborConstr(0)] public partial record Dot(long X) : CborRecord, IShape;
            [CborSerializable, {{shape}}]
            public partial record Late([CborOrder(0)] int Kind, [CborOrder(1), CborUnionHint("Kind", 0, typeof(Dot))] IShape Item) : CborRecord;
            [CborSerializable, {{shape}}]
            public partial record Early([CborOrder(0), CborUnionHint("Kind", 0, typeof(Dot))] IShape Item, [CborOrder(1)] int Kind) : CborRecord;
            [CborSerializable, CborList]
            public readonly partial record struct Ahead : ICborType
            {
                [CborOrder(0), CborUnionHint(nameof(Kind), 0, typeof(Dot))] public partial IShape Item { get; }
                [CborOrder(1)] public partial int Kind { get; }
            }
            [CborSerializable, CborMap]
            public partial record Keyed([CborProperty(0), CborUnionHint("Kind", 0, typeof(Dot))] IShape Item, [CborProperty(1)] int Kind) : CborRecord;
            """;
        GeneratorDriverRunResult result = CreateDriver()
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("EarlyHintProbe", source), out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "CHCB026");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("Item", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        Assert.Contains("Member 'Item' of 'EarlyHintProbe.Early' has a [CborUnionHint] on 'Kind', which comes after it", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
