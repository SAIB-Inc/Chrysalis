using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A type another assembly declares is not among the models, but its attributes say what it is on the wire: a case whose
    // second item is such a list, map or constructor record is told from one whose second item is an integer, as a record of
    // the same assembly is. A type that declares no codec stays unknown, and the two cases overlap.
    [Theory]
    [InlineData("ShapeLib.Listed", false)]
    [InlineData("ShapeLib.Mapped", false)]
    [InlineData("ShapeLib.Data", false)]
    [InlineData("ShapeLib.Plain", true)]
    public void ReferencedRecordMembersTellSameIndexCasesApart(string member, bool overlaps)
    {
        CSharpCompilation source = CreateCompilation("ShapeLib", "global using System.Collections.Generic;\n" + IncrementalImports + """
            namespace ShapeLib;
            [CborSerializable, CborList] public partial record Listed([CborOrder(0)] int Value) : CborRecord;
            [CborSerializable, CborMap] public partial record Mapped([CborProperty(0)] int Value) : CborRecord;
            [PlutusData(0)] public partial record Data([CborOrder(0)] int Value) : CborRecord;
            public sealed class Plain;
            """);
        _ = CreateDriver().RunGeneratorsAndUpdateCompilation(source, out Compilation library, out _, cancellationToken: TestContext.Current.CancellationToken);
        using MemoryStream image = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = library.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        CSharpCompilation input = CreateCompilation("ShapeUser", IncrementalImports + $$"""
            namespace ShapeUser;
            [CborSerializable, CborUnion] public partial interface IAnswer : ICborType;
            [CborSerializable, CborList, CborIndex(2)] public partial record ById([CborOrder(0)] int Tag, [CborOrder(1)] {{member}} Id) : CborRecord, IAnswer;
            [CborSerializable, CborList, CborIndex(2)] public partial record ByHeight([CborOrder(0)] int Tag, [CborOrder(1)] ulong Height) : CborRecord, IAnswer;
            """).AddReferences(MetadataReference.CreateFromImage(image.ToArray()));
        GeneratorDriverRunResult result = CreateDriver().RunGenerators(input, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();

        Assert.Equal(overlaps ? 1 : 0, result.Diagnostics.Count(diagnostic => diagnostic.Id == "CHCB002"));
    }

    // A case that wraps one value is probed by what the value is on the wire: a hash is a byte string, whether its type
    // is declared in the same assembly or in a referenced one.
    [Theory]
    [InlineData("Own")]
    [InlineData("Chrysalis.Codec.Types.BlockHash")]
    [InlineData("byte[]")]
    public void OneValueCaseWrappingAHashHasAProbeKey(string member)
    {
        CSharpCompilation input = CreateCompilation("WrapUser", IncrementalImports + $$"""
            namespace WrapUser;
            [CborHash(32)] public readonly partial struct Own;
            [CborSerializable, CborUnion] public partial interface IAnswer : ICborType;
            [CborSerializable] public partial record Wrap({{member}} Value) : CborRecord, IAnswer;
            [CborSerializable] public partial record Count(ulong Value) : CborRecord, IAnswer;
            """);
        GeneratorDriver driver = CreateDriver().RunGenerators(input, cancellationToken: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(driver.GetRunResult().Diagnostics, diagnostic => diagnostic.Id == "CHCB001");
        Assert.Contains("CborDataItemType.ByteString", GeneratedText(driver, "WrapUser.IAnswer"), StringComparison.Ordinal);
    }
}
