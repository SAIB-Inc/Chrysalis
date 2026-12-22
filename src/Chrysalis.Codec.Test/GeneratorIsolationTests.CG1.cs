using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    [Theory]
    [InlineData("CborSerializable")]
    [InlineData("PlutusData(0)")]
    public void HashWithSerializableOrPlutusDataOnOneStructIsChcb008(string attribute)
    {
        GeneratorDriverRunResult result = CreateDriver().RunGenerators(CreateCompilation("HashAndSerializableProbe", IncrementalImports + $"""
            namespace Snapshot;
            [CborHash(32), {attribute}] public readonly partial struct Both;
            [CborSerializable, CborList] public partial record Other([CborOrder(0)] int Value) : CborRecord;
            """), cancellationToken: CancellationToken.None).GetRunResult();
        Assert.Null(result.Results.Single().Exception);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Id == "CS8785");
        _ = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "CHCB008");
        Assert.Contains(result.Results.Single().GeneratedSources, source => source.HintName.Contains("Other", StringComparison.Ordinal));
    }

    [Fact]
    public void InterfaceUnionReadsNonNegativeIntCase()
    {
        Type reader = Assembly.Load(EmitUnionProbe(CreateCompilation("InterfaceIntCaseProbe", IncrementalImports + """
            namespace Probe;
            [CborSerializable, CborUnion]
            public partial interface IValue : ICborType;
            [CborSerializable]
            public readonly partial record struct Number : IValue
            {
                public partial int Value { get; }
            }
            [CborSerializable]
            public readonly partial record struct Text : IValue
            {
                public partial string Value { get; }
            }
            public static class Reader
            {
                public static bool ReadsFive() => IValue.Read(new byte[] { 0x05 }) is Number { Value: 5 };
            }
            """))).GetType("Probe.Reader", throwOnError: true)!;
        Assert.True(reader.GetMethod("ReadsFive")!.CreateDelegate<Func<bool>>()());
    }

    [Fact]
    public void StructUnionReadsOmittedOptionalSeparatingField()
    {
        Assembly assembly = Assembly.Load(EmitUnionProbe(CreateCompilation("OmittedSeparatingFieldProbe", IncrementalImports + """
            using System.Runtime.CompilerServices;
            #nullable enable
            namespace Probe;
            [CborSerializable, CborUnion]
            public readonly partial union U(A, B) : ICborType;
            [CborSerializable, CborList, CborIndex(0)]
            public readonly partial record struct A : ICborType
            {
                [CborOrder(0)] public partial int Tag { get; }
                [CborOrder(1)] public partial ulong N { get; }
                [CborOrder(2)] public partial string? Note { get; }
            }
            [CborSerializable, CborList, CborIndex(0)]
            public readonly partial record struct B : ICborType
            {
                [CborOrder(0)] public partial int Tag { get; }
                [CborOrder(1)] public partial ulong N { get; }
                [CborOrder(2)] public partial byte[] Data { get; }
            }
            """)));
        MethodInfo read = assembly.GetType("Probe.U", throwOnError: true)!.GetMethod("Read", [typeof(ReadOnlyMemory<byte>)])!;
        IUnion shortForm = (IUnion)read.Invoke(null, [new ReadOnlyMemory<byte>([0x82, 0x00, 0x05])])!;
        Assert.Equal("Probe.A", shortForm.Value!.GetType().FullName);
    }
}
