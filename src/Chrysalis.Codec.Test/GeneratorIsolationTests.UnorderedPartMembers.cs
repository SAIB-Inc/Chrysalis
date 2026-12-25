using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    private const string PartStorage = """
        public class Storage
        {
            public ReadOnlyMemory<byte> Raw { get; set; }
            public bool IsIndefinite { get; set; }
            public ulong ConstrIndex { get; set; }
        }
        """;

    // A member without [CborOrder] of a type whose members come from more than one part is refused at the member, for a class and a record struct,
    // since the order of the files would decide its place in the encoding. A part counts by its members, one named with @ (a keyword) too.
    [Theory]
    [InlineData("[CborSerializable, CborList] public partial class Pay : Storage { [CborOrder(0)] public long Amount { get; } public Pay(long amount, long fee) => (Amount, Fee) = (amount, fee); }",
        "public partial class Pay { public long Fee { get; } }")]
    [InlineData("[CborSerializable, CborList] public readonly partial record struct Pay : ICborType { [CborOrder(0)] public partial long Amount { get; } }",
        "public partial record struct Pay { public partial long Fee { get; } }")]
    [InlineData("[CborSerializable, CborList] public partial class Pay : Storage { [CborOrder(0)] public long @event { get; } public Pay(long @event, long fee) => (this.@event, Fee) = (@event, fee); }",
        "public partial class Pay { public long Fee { get; } }")]
    public void UnorderedMemberOfATypeOfSeveralPartsIsAnError(string main, string extra)
    {
        SyntaxTree first = ParseIncremental("Pay.cs", "namespace Snapshot;\n" + PartStorage + "\n" + main);
        SyntaxTree second = ParseIncremental("Pay.Extra.cs", "namespace Snapshot;\n" + extra, includeGlobals: false);
        GeneratorDriverRunResult result = CreateDriver().RunGenerators(IncrementalCompilation("UnorderedPartProbe", first, second),
            cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CHCB027", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("Fee", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        Assert.Contains("the members of 'Snapshot.Pay' come from more than one part", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A positional record's parameter is asked for [CborOrder] too: without one it would sort behind an ordered member of another part,
    // and the two values would change places on the wire, so it is refused at the parameter.
    [Fact]
    public void UnorderedParameterOfARecordOfSeveralPartsIsAnError()
    {
        SyntaxTree first = ParseIncremental("Deal.cs", "namespace Snapshot;\n[CborSerializable, CborList] public partial record Deal(long Amount) : CborRecord;");
        SyntaxTree second = ParseIncremental("Deal.Extra.cs", "namespace Snapshot;\npublic partial record Deal { [CborOrder(1)] public long Fee { get; init; } }", includeGlobals: false);
        GeneratorDriverRunResult result = CreateDriver().RunGenerators(IncrementalCompilation("UnorderedParameterProbe", first, second),
            cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CHCB027", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("Amount", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        Assert.Contains("Member 'Amount' of 'Snapshot.Deal' has no [CborOrder]", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // When every member of a class of several parts has [CborOrder], that order holds across the files and CHCB011 does not speak;
    // a positional record's parameter with its [CborOrder] stands beside an ordered member of another part.
    [Fact]
    public void OrderedMembersOfATypeOfSeveralPartsAreAccepted()
    {
        SyntaxTree first = ParseIncremental("Pay.cs", "namespace Snapshot;\n" + PartStorage + """

            [CborSerializable, CborList] public partial class Pay : Storage
            {
                [CborOrder(0)] public long Amount { get; }
                [CborOrder(2)] public long Tip { get; }
                public Pay(long amount, long fee, long tip) => (Amount, Fee, Tip) = (amount, fee, tip);
            }
            [CborSerializable, CborList] public partial record Deal([CborOrder(0)] long Amount) : CborRecord;
            """);
        SyntaxTree second = ParseIncremental("Pay.Extra.cs", """
            namespace Snapshot;
            public partial class Pay { [CborOrder(1)] public long Fee { get; } }
            public partial record Deal { [CborOrder(1)] public long Fee { get; init; } }
            """, includeGlobals: false);
        GeneratorDriverRunResult result = CreateDriver().RunGenerators(IncrementalCompilation("OrderedPartProbe", first, second),
            cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Assert.Empty(result.Diagnostics);
    }

    // Two members of one [CborOrder] number in a type whose members come from more than one part are refused at the second,
    // since where they are declared, not their numbers, would decide which comes first in the encoding.
    [Theory]
    [InlineData("[CborSerializable, CborList] public partial class Pay : Storage { [CborOrder(0)] public long Amount { get; } public Pay(long amount, long fee) => (Amount, Fee) = (amount, fee); }",
        "public partial class Pay { [CborOrder(0)] public long Fee { get; } }", "Amount")]
    [InlineData("[CborSerializable, CborList] public partial record Pay([CborOrder(0)] long Amount) : CborRecord;",
        "public partial record Pay { [CborOrder(0)] public long Fee { get; init; } }", "Fee")]
    public void SharedOrderInATypeOfSeveralPartsIsAnError(string main, string extra, string second)
    {
        SyntaxTree first = ParseIncremental("Pay.cs", "namespace Snapshot;\n" + PartStorage + "\n" + main);
        SyntaxTree other = ParseIncremental("Pay.Extra.cs", "namespace Snapshot;\n" + extra, includeGlobals: false);
        GeneratorDriverRunResult result = CreateDriver().RunGenerators(IncrementalCompilation("SharedPartOrderProbe", first, other),
            cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CHCB031", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(second, diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        Assert.Contains($"Member '{second}' of 'Snapshot.Pay' has [CborOrder(0)], as member", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
