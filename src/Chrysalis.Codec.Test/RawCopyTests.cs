using System.Buffers;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Network.Cbor.LocalStateQuery;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Chrysalis.Codec.Test;

/// <summary>A decoded record class keeps its bytes until a field is assigned; then it writes the change (#262). A type with a member that can be set any other way, a record's body member or a class's setter, keeps none.</summary>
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
    public void AnEditReachesOnlyTheRecordsAssigned(bool child, string expected) => Check<DepthOneA>("8200811801", expected, DepthOneA.Write,
        decoded => child ? decoded with { Value = decoded.Value with { Value = 2 } } : decoded with { Index = 1 },
        changed => (changed.Index, changed.Value.Value));

    [Theory]
    [InlineData("A2011801021803", null, "A2011801021803")] // a plain copy
    [InlineData("A2011801021803", 4, "A20104021803")] // the unknown pair follows the field
    [InlineData("A2021803011801", 4, "A20218030104")] // the unknown pair comes first
    [InlineData("BF011801021803FF", 4, "BF0104021803FF")] // an indefinite map stays indefinite
    [InlineData("A1011801", 4, "A10104")] // no unknown pair: the record is written anew
    public void AMapKeepsThePairsItHasNoFieldFor(string original, int? value, string expected) => Check<KeyedEager>(original, expected, KeyedEager.Write,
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

    // BodyMembers declares Second and Third in its body, where an edit cannot be seen, so it keeps no bytes and writes its members as they are.
    [Fact]
    public void ABodyInitChangedByWithIsWritten() => Check<BodyMembers>("83010203", "83010403", BodyMembers.Write,
        decoded => decoded with { Second = 4 }, changed => changed.Second);

    [Fact]
    public void ABodySetterAssignedInPlaceIsWritten()
    {
        BodyMembers decoded = CborSerializer.Deserialize<BodyMembers>(Convert.FromHexString("83010203"));
        decoded.Third = 4;
        Assert.Equal(Paths("83010204"), Paths(decoded, BodyMembers.Write));
    }

    [Fact]
    public void ABodyInitChangedAfterCreateIsWritten() =>
        Assert.Equal(Paths("83010403"), Paths(BodyMembers.Create(1, 2, 3) with { Second = 4 }, BodyMembers.Write));

    // The same wire, its first member a two-byte 1: the positional record writes it back as it was read, BodyMembers in one byte.
    [Fact]
    public void APositionalRecordStillWritesItsOriginalBytes()
    {
        byte[] wire = Convert.FromHexString("8318010203");
        Assert.Equal(Paths("8318010203"), Paths(CborSerializer.Deserialize<PositionalMembers>(wire) with { }, PositionalMembers.Write));
        Assert.Equal(Paths("83010203"), Paths(CborSerializer.Deserialize<BodyMembers>(wire) with { }, BodyMembers.Write));
    }

    // {1: 1, 2: 3, 3: 5}: key 2 is no field of BodyKeyed, which keeps no bytes, so that pair is not written again, edited or not.
    [Fact]
    public void AMapThatKeepsNoBytesDropsThePairsItHasNoFieldFor()
    {
        BodyKeyed decoded = CborSerializer.Deserialize<BodyKeyed>(Convert.FromHexString("A3010102030305"));
        Assert.Equal(Paths("A201010305"), Paths(decoded with { }, BodyKeyed.Write));
        Assert.Equal(Paths("A201010306"), Paths(decoded with { Extra = 6 }, BodyKeyed.Write));
    }

    // A class has no with; a setter of its own assigned in place is written, and the first member, read as a two-byte 1, in one byte.
    [Fact]
    public void AClassSetterAssignedAfterReadIsWritten()
    {
        SetterClass decoded = CborSerializer.Deserialize<SetterClass>(Convert.FromHexString("82180102"));
        decoded.Second = 4;
        Assert.Equal(Paths("820104"), Paths(decoded, SetterClass.Write));
    }

    [Fact]
    public void AClassSetterAssignedAfterCreateIsWritten()
    {
        SetterClass created = SetterClass.Create(1, 2);
        created.Second = 4;
        Assert.Equal(Paths("820104"), Paths(created, SetterClass.Write));
    }

    // InitClass has no setter, and no with reaches the init of a class: nothing can change it after Read, so it writes the bytes it was read from.
    [Fact]
    public void AClassWithoutASetterStillWritesItsOriginalBytes() =>
        Assert.Equal(Paths("82180102"), Paths(CborSerializer.Deserialize<InitClass>(Convert.FromHexString("82180102")), InitClass.Write));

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

[CborSerializable, CborList]
public partial record PositionalMembers([CborOrder(0)] long First, [CborOrder(1)] long Second, [CborOrder(2)] long Third) : CborRecord;

[CborSerializable, CborList]
public partial record BodyMembers([CborOrder(0)] long First) : CborRecord
{
    [CborOrder(1)] public long Second { get; init; }
    [CborOrder(2)] public long Third { get; set; }

    public BodyMembers(long first, long second, long third) : this(first) => (Second, Third) = (second, third);
}

[CborSerializable, CborMap]
public partial record BodyKeyed([CborProperty(1)] int Value) : CborRecord
{
    [CborProperty(3)] public int Extra { get; init; }

    public BodyKeyed(int value, int extra) : this(value) => Extra = extra;
}

// A class cannot derive from CborRecord, and the generator reads every property a class declares, so Raw and its kin come from a base class.
public abstract class ClassBytes : ICborType
{
    public ReadOnlyMemory<byte> Raw { get; set; }
    public ulong ConstrIndex => 0;
    public bool IsIndefinite { get; set; }
}

[CborSerializable, CborList]
public partial class SetterClass(long first, long second) : ClassBytes
{
    [CborOrder(0)] public long First { get; } = first;
    [CborOrder(1)] public long Second { get; set; } = second;
}

[CborSerializable, CborList]
public partial class InitClass(long first, long second) : ClassBytes
{
    [CborOrder(0)] public long First { get; init; } = first;
    [CborOrder(1)] public long Second { get; } = second;
}
