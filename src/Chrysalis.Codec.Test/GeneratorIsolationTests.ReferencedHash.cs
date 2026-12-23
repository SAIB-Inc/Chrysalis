using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // Two cases share index 2 and differ in the kind of their second item. BlockHash is declared in Chrysalis.Codec,
    // which the probe only references: it is a member of the first case, or the type argument that closes it.
    [Theory]
    [InlineData("ById")]
    [InlineData("Box<BlockHash>")]
    public void SameIndexCasesAreToldApartByAReferencedHash(string first)
    {
        string source = $$"""
            #nullable enable
            global using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace ReferencedHashProbe;

            [CborSerializable, CborList, CborIndex(2)]
            public readonly partial record struct ById : ICborType
            {
                [CborOrder(0)] public partial int Tag { get; }
                [CborOrder(1)] public partial BlockHash Id { get; }
            }

            [CborSerializable, CborList, CborIndex(2)]
            public readonly partial record struct Box<T> : ICborType
            {
                [CborOrder(0)] public partial int Tag { get; }
                [CborOrder(1)] public partial T Id { get; }
            }

            [CborSerializable, CborList, CborIndex(2)]
            public readonly partial record struct ByHeight : ICborType
            {
                [CborOrder(0)] public partial int Tag { get; }
                [CborOrder(1)] public partial ulong Height { get; }
            }

            [CborSerializable, CborUnion]
            public readonly partial union Answer({{first}}, ByHeight) : ICborType;

            public static class Probe
            {
                public static void Exercise()
                {
                    byte[] id = [0x82, 0x02, 0x58, 0x20, .. new byte[32]];
                    byte[] height = [0x82, 0x02, 0x05];
                    if (Answer.Read(id) is not {{first}} { Tag: 2 } byId || !CborSerializer.Serialize(new Answer(byId)).AsSpan().SequenceEqual(id))
                        throw new InvalidOperationException("The byte-string case failed.");
                    if (Answer.Read(height) is not ByHeight { Tag: 2, Height: 5 } byHeight || !CborSerializer.Serialize(new Answer(byHeight)).AsSpan().SequenceEqual(height))
                        throw new InvalidOperationException("The integer case failed.");
                    try { _ = Answer.Read(new byte[] { 0x82, 0x02, 0x61, 0x61 }); throw new InvalidOperationException("A text item is neither case."); }
                    catch (CborDecodeException) { }
                }
            }
            """;
        RunUnionProbe(Assembly.Load(EmitUnionProbe(CreateCompilation("ReferencedHashProbe", source))), "ReferencedHashProbe");
    }

    // A hash is registered by the assembly that declares it. An assembly that references it reads it as a byte string
    // only when its declaration passes CHCB008's rule as far as metadata shows it, and registers nothing for it either way.
    [Theory]
    [InlineData("Own", true)]
    [InlineData("HashLib.Valid", true)]
    [InlineData("HashLib.Valid?", true)]
    [InlineData("HashLib.NotReadOnly", false)]
    [InlineData("HashLib.NoSize", false)]
    [InlineData("HashLib.AlsoData", false)]
    public void ReferencedTypeIsAByteStringOnlyAsAValidHash(string member, bool bytes)
    {
        CSharpCompilation library = CreateCompilation("HashLib", """
            using Chrysalis.Codec.Serialization.Attributes;
            namespace HashLib;
            [CborHash(32)] public readonly partial struct Valid;
            [CborHash(32)] public partial struct NotReadOnly;
            [CborHash(0)] public readonly partial struct NoSize;
            [PlutusData(0), CborHash(32)] public readonly partial struct AlsoData;
            """);
        using MemoryStream image = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = library.Emit(image, cancellationToken: CancellationToken.None);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        CSharpCompilation input = CreateCompilation("HashUser", IncrementalImports + $$"""
            namespace HashUser;
            [CborHash(32)] public readonly partial struct Own;
            [CborSerializable, CborUnion] public partial interface IAnswer : ICborType;
            [CborSerializable, CborList, CborIndex(2)] public partial record ById([CborOrder(0)] int Tag, [CborOrder(1)] {{member}} Id) : CborRecord, IAnswer;
            [CborSerializable, CborList, CborIndex(2)] public partial record ByHeight([CborOrder(0)] int Tag, [CborOrder(1)] ulong Height) : CborRecord, IAnswer;
            """).AddReferences(MetadataReference.CreateFromImage(image.ToArray()));
        GeneratorDriver driver = CreateDriver().RunGenerators(input, cancellationToken: CancellationToken.None);
        GeneratorDriverRunResult result = driver.GetRunResult();

        Assert.Equal(bytes, GeneratedText(driver, "HashUser.IAnswer").Contains("CborDataItemType.ByteString", StringComparison.Ordinal));
        Assert.Equal(bytes ? 0 : 1, result.Diagnostics.Count(diagnostic => diagnostic.Id == "CHCB002"));
        Assert.Contains("global::HashUser.Own", RegistrationText(driver), StringComparison.Ordinal);
        Assert.DoesNotContain("HashLib", RegistrationText(driver), StringComparison.Ordinal);
        Assert.DoesNotContain(result.Results.Single().GeneratedSources, generated => generated.HintName.StartsWith("HashLib.", StringComparison.Ordinal));
    }
}
