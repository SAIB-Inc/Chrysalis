using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // The generated files name System and System.Collections.Generic types (a reader's exceptions and memory, a map
    // record's dictionaries), so they import what they use, and a project that imports nothing of its own compiles them.
    // The source holds only the three Chrysalis usings its attributes need.
    [Theory]
    [InlineData("[CborSerializable, CborList] public partial record Listed([CborOrder(0)] int Value) : CborRecord;")]
    [InlineData("[CborSerializable, CborMap] public partial record Mapped([CborProperty(0)] int Value) : CborRecord;")]
    [InlineData("[CborSerializable, CborConstr(2)] public partial record Built([CborOrder(0)] int Value) : CborRecord;")]
    [InlineData("[CborSerializable, CborList] public partial record Collected([CborOrder(0)] System.Collections.Generic.List<int> Items, [CborOrder(1)] System.Collections.Generic.Dictionary<int, int> Pairs) : CborRecord;")]
    [InlineData("""
        [CborSerializable, CborUnion] public abstract partial record Message : CborRecord;
        [CborSerializable, CborList, CborIndex(0)] public partial record Count([CborOrder(0)] int Kind, [CborOrder(1)] int Value) : Message;
        [CborSerializable, CborList, CborIndex(1)] public partial record Flag([CborOrder(0)] int Kind, [CborOrder(1)] bool Value) : Message;
        """)]
    [InlineData(LazySample)]
    [InlineData("[CborHash(32)] public readonly partial struct Own;")]
    public void GeneratedCodeCompilesWithoutImplicitImports(string declarations)
    {
        SyntaxTree tree = ParseIncremental("Model.cs", "namespace ImportsUser;\n" + declarations, includeGlobals: false);
        _ = CreateDriver().RunGeneratorsAndUpdateCompilation(IncrementalCompilation("ImportsUser", tree), out Compilation output, out _, cancellationToken: TestContext.Current.CancellationToken);
        using MemoryStream image = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
    }
}
