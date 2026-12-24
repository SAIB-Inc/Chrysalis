using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    private const string ConstructorNamesStorage = """
        public class Storage
        {
            public ReadOnlyMemory<byte> Raw { get; set; }
            public bool IsIndefinite { get; set; }
            public ulong ConstrIndex { get; set; }
        }
        """;

    // A class whose constructor takes its members in another order than they are declared is read by name: each member goes to the
    // parameter of its name, and Create takes them in the constructor's order.
    [Theory]
    [InlineData("PrimaryConstructorNamesProbe", "public partial class Pay(long fee, long amount) : Storage { [CborOrder(0)] public long Amount { get; } = amount; [CborOrder(1)] public long Fee { get; } = fee; }")]
    [InlineData("ExplicitConstructorNamesProbe", "public partial class Pay : Storage { [CborOrder(0)] public long Amount { get; } [CborOrder(1)] public long Fee { get; } public Pay(long fee, long amount) => (Fee, Amount) = (fee, amount); }")]
    public void AClassIsReadThroughItsConstructorByName(string name, string declaration)
    {
        Type type = CompileCollectionProbe(name, ConstructorNamesStorage + "\n[CborSerializable, CborList]\n" + declaration).GetType(name + ".Pay", throwOnError: true)!;
        object model = type.GetMethod("Read", [typeof(ReadOnlyMemory<byte>)])!.Invoke(null, [new ReadOnlyMemory<byte>(Convert.FromHexString("820102"))])!;
        Assert.Equal(1L, type.GetProperty("Amount")!.GetValue(model));
        Assert.Equal(2L, type.GetProperty("Fee")!.GetValue(model));
        Assert.Equal("fee,amount", string.Join(",", type.GetMethod("Create")!.GetParameters().Select(static parameter => parameter.Name)));
    }

    // A member named with @ (a keyword) answers the constructor parameter of its name too: the class builds, is read through that
    // constructor, and Create takes the members in its order and writes the bytes they were read from.
    [Fact]
    public void AClassMemberNamedByAKeywordAnswersItsParameter()
    {
        Type type = CompileCollectionProbe("KeywordConstructorProbe", ConstructorNamesStorage + "\n[CborSerializable, CborList]\npublic partial class Pay : Storage { [CborOrder(0)] public long Amount { get; } [CborOrder(1)] public long @event { get; } public Pay(long @event, long amount) => (this.@event, Amount) = (@event, amount); }")
            .GetType("KeywordConstructorProbe.Pay", throwOnError: true)!;
        (object model, int consumed) = ReadBox(type, Convert.FromHexString("820102"));
        Assert.Equal(3, consumed);
        Assert.Equal(1L, type.GetProperty("Amount")!.GetValue(model));
        Assert.Equal(2L, type.GetProperty("event")!.GetValue(model));
        Assert.Equal("event,amount", string.Join(",", type.GetMethod("Create")!.GetParameters().Select(static parameter => parameter.Name)));
        Assert.Equal("820102", WriteBox(type, type.GetMethod("Create")!.Invoke(null, [2L, 1L])!));
    }

    // A constructor parameter that no member answers by name is an error at that parameter.
    [Fact]
    public void AConstructorParameterThatNoMemberAnswersIsAnError()
    {
        string source = $$"""
            global using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace UnansweredParameterProbe;
            {{ConstructorNamesStorage}}
            [CborSerializable, CborList]
            public partial class Pay(long charge, long amount) : Storage
            {
                [CborOrder(0)] public long Amount { get; } = amount;
                [CborOrder(1)] public long Fee { get; } = charge;
            }
            """;
        GeneratorDriverRunResult result = CreateDriver().RunGenerators(CreateCompilation("UnansweredParameterProbe", source),
            cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CHCB018", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("charge", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        Assert.Contains("no member is named 'charge'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A [CborMap] class is read by name too, whatever order its keys come in and with a key left out, and Create takes the members in the
    // constructor's order.
    [Theory]
    [InlineData("MapKeysOutOfOrderProbe", "a2016162006161", "a", "b")]
    [InlineData("MapKeyMissingProbe", "a1016162", null, "b")]
    public void AMapClassIsReadThroughItsConstructorByName(string name, string wire, string? family, string given)
    {
        Type type = CompileCollectionProbe(name, ConstructorNamesStorage + "\n[CborSerializable, CborMap]\npublic partial class Person(string? given, string? family) : Storage { [CborProperty(0)] public string? Family { get; } = family; [CborProperty(1)] public string? Given { get; } = given; }").GetType(name + ".Person", throwOnError: true)!;
        object model = type.GetMethod("Read", [typeof(ReadOnlyMemory<byte>)])!.Invoke(null, [new ReadOnlyMemory<byte>(Convert.FromHexString(wire))])!;
        Assert.Equal(family, type.GetProperty("Family")!.GetValue(model));
        Assert.Equal(given, type.GetProperty("Given")!.GetValue(model));
        Assert.Equal("given,family", string.Join(",", type.GetMethod("Create")!.GetParameters().Select(static parameter => parameter.Name)));
    }

    // A [CborMap] class's constructor parameter that no member answers by name is the same error.
    [Fact]
    public void AMapClassConstructorParameterThatNoMemberAnswersIsAnError()
    {
        string source = $$"""
            global using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace UnansweredMapParameterProbe;
            {{ConstructorNamesStorage}}
            [CborSerializable, CborMap]
            public partial class Pay(long charge, long amount) : Storage
            {
                [CborProperty(0)] public long Amount { get; } = amount;
                [CborProperty(1)] public long Fee { get; } = charge;
            }
            """;
        GeneratorDriverRunResult result = CreateDriver().RunGenerators(CreateCompilation("UnansweredMapParameterProbe", source),
            cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CHCB018", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("charge", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
    }
}
