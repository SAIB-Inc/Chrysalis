using System.Buffers;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Network.Cbor.LocalStateQuery;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Chrysalis.Codec.Test;

/// <summary>A decoded record class keeps its bytes until a field is assigned; then it writes the change (#262).</summary>
public class RawCopyTests
{
    [Theory]
    [InlineData("1801", null, "1801")] // a plain copy keeps the two-byte 1
    [InlineData("1801", 2L, "02")]
    public void ARecordThatHoldsItsOwnBytesWritesAnEdit(string original, long? value, string expected) => Check<OwnBytesNumber>(original, expected, OwnBytesNumber.Write,
        decoded => value is { } edit ? decoded with { Value = edit } : decoded with { }, changed => changed.Value);

    [Fact]
    public void ARecordOnTheBaseClassWritesAnEdit() => Check<LengthFields>("6161", "626262", LengthFields.Write,
        decoded => decoded with { Value = "bb" }, changed => changed.Value);

    // GlobalQuery declares Query by hand and keeps its arguments, here a two-byte 2, as bytes.
    [Fact]
    public void AHandWrittenInitDoesTheSame() => Check<GlobalQuery>("82011802", "82031802", GlobalQuery.Write,
        decoded => decoded with { Query = 3 }, changed => changed.Query);

    [Theory]
    [InlineData(false, "8201811801")] // Index 0 becomes 1; the untouched child keeps its two-byte 1
    [InlineData(true, "82008102")] // the child is replaced by a copy of itself that holds 2
    public void AnEditReachesOnlyTheRecordsAssigned(bool child, string expected) => Check<X6DepthOneA>("8200811801", expected, X6DepthOneA.Write,
        decoded => child ? decoded with { Value = decoded.Value with { Value = 2 } } : decoded with { Index = 1 },
        changed => (changed.Index, changed.Value.Value));

    [Theory]
    [InlineData("A2011801021803", null, "A2011801021803")] // a plain copy
    [InlineData("A2011801021803", 4, "A20104021803")] // the unknown pair follows the field
    [InlineData("A2021803011801", 4, "A20218030104")] // the unknown pair comes first
    [InlineData("BF011801021803FF", 4, "BF0104021803FF")] // an indefinite map stays indefinite
    [InlineData("A1011801", 4, "A10104")] // no unknown pair: the record is written anew
    public void AMapKeepsThePairsItHasNoFieldFor(string original, int? value, string expected) => Check<X7KeyedEager>(original, expected, X7KeyedEager.Write,
        decoded => value is { } edit ? decoded with { Value = edit } : decoded with { }, changed => changed.Value);

    // {0: [1], 24: [], 1: [2]}: key 24 is no field of CostMdls, and the 1 takes two bytes.
    [Theory]
    [InlineData(false, "A2181880018102")] // a field set to null leaves the map
    [InlineData(true, "A40081180118188001810202811801")] // a new field goes to the end; the others keep their bytes
    public void AMapWithAnUnknownPairDropsAndAddsFields(bool add, string expected) => Check<CostMdls>("A300811801181880018102", expected, CostMdls.Write,
        decoded => add ? decoded with { PlutusV3 = decoded.PlutusV1 } : decoded with { PlutusV1 = null },
        changed => (changed.PlutusV1.HasValue, changed.PlutusV2.HasValue, changed.PlutusV3.HasValue));

    [Theory]
    [InlineData(true, "1803")] // Raw assigned after the field: those bytes are written
    [InlineData(false, "02")] // the field assigned after Raw: the field is written
    public void TheLastAssignmentDecides(bool rawLast, string expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        OwnBytesNumber decoded = CborSerializer.Deserialize<OwnBytesNumber>(Convert.FromHexString("1801"));
        byte[] forced = Convert.FromHexString("1803");
        OwnBytesNumber changed = rawLast ? decoded with { Value = 2, Raw = forced } : decoded with { Raw = forced, Value = 2 };
        Assert.Equal(Paths(expected), Paths(changed, OwnBytesNumber.Write));
    }

    [Fact]
    public void OnlyThePositionalPropertiesTheCompilerWouldMakeAreDeclared()
    {
        Compilation input = GeneratorIsolationTests.CreateCompilation("RawCopySurface", """
            global using System;
            global using System.Collections.Generic;
            global using System.Linq;
            #nullable enable
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace Surface;
            /// <summary>A sample.</summary>
            /// <param name="Name">The
            ///   name.</param>
            /// <param name="Note">A note.</param>
            /// <param name="Aimed">Its attribute is aimed at the property.</param>
            /// <param name="Own">Declared by hand below.</param>
            [CborSerializable, CborList]
            public partial record Sample([CborOrder(0)] string Name, [CborOrder(1)] string? Note, [property: CborOrder(2)] int Aimed, [CborOrder(3)] int Own) : CborRecord
            {
                /// <summary>Declared by hand.</summary>
                public int Own { get; init; } = Own;
            }
            public static class Use
            {
                public static Sample Edit(Sample sample)
                {
                    (string name, string? note, int aimed, int own) = sample;
                    return new Sample(name, note, aimed, own) with { Name = "b", Note = null };
                }
            }
            """);
        _ = GeneratorIsolationTests.CreateDriver().RunGeneratorsAndUpdateCompilation(input, out Compilation output, out _, cancellationToken: CancellationToken.None);
        Assert.DoesNotContain(output.GetDiagnostics(cancellationToken: CancellationToken.None), static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        INamedTypeSymbol sample = output.GetTypeByMetadataName("Surface.Sample")!;
        IPropertySymbol Property(string name) => Assert.Single(sample.GetMembers(name).OfType<IPropertySymbol>());
        bool Declared(string name) => Property(name).DeclaringSyntaxReferences.Any(static reference => reference.GetSyntax(CancellationToken.None) is PropertyDeclarationSyntax);

        Assert.True(Declared("Name"));
        Assert.True(Declared("Note"));
        Assert.False(Declared("Aimed"));
        Assert.True(Property("Name").SetMethod!.IsInitOnly);
        Assert.Equal(NullableAnnotation.NotAnnotated, Property("Name").NullableAnnotation);
        Assert.Equal(NullableAnnotation.Annotated, Property("Note").NullableAnnotation);
        Assert.Contains("<summary>The name.</summary>", Property("Name").GetDocumentationCommentXml(cancellationToken: CancellationToken.None), StringComparison.Ordinal);
        Assert.Contains("Declared by hand.", Property("Own").GetDocumentationCommentXml(cancellationToken: CancellationToken.None), StringComparison.Ordinal);
    }

    private static void Check<T>(string original, string expected, Action<IBufferWriter<byte>, T> write, Func<T, T> edit, Func<T, object> field)
        where T : ICborType
    {
        T decoded = CborSerializer.Deserialize<T>(Convert.FromHexString(original));
        T changed = edit(decoded);
        Assert.Equal(Paths(expected), Paths(changed, write));
        Assert.Equal(field(changed), field(CborSerializer.Deserialize<T>(CborSerializer.Serialize(changed))));
        Assert.Equal(Paths(original), Paths(decoded, write));
    }

    // The three ways out and the length in one string, so that one failure shows them all.
    private static string Paths<T>(T value, Action<IBufferWriter<byte>, T> write) where T : ICborType
    {
        ArrayBufferWriter<byte> output = new();
        write(output, value);
        return $"{Convert.ToHexString(CborSerializer.Serialize(value))} {Convert.ToHexString(CborSerializer.SerializeToMemory(value).Span)} {Convert.ToHexString(output.WrittenSpan)} {CborSerializer.GetEncodedLength(value)}";
    }

    private static string Paths(string hex) => $"{hex} {hex} {hex} {hex.Length / 2}";
}

[CborSerializable]
public partial record OwnBytesNumber(long Value) : ICborType
{
    public ReadOnlyMemory<byte> Raw { get; set; }
    public ulong ConstrIndex => 0;
    public bool IsIndefinite { get; set; }
}
