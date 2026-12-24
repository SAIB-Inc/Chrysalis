using System.Globalization;
using System.Reflection;
using Chrysalis.Codec.Serialization;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // A [CborMap] or one-member record struct runs its validator at Read, as a list does.
    [Theory]
    [InlineData("MapValidatorProbe", "CborSerializable, CborMap", "[CborProperty(0)] ", "A10000", "A10020")]
    [InlineData("SingleValidatorProbe", "CborSerializable", "", "00", "20")]
    public void LazyMapAndSingleValueReadersRunTheValidator(string name, string attributes, string member, string valid, string invalid)
    {
        Type type = CompileCollectionProbe(name, $$"""
            [{{attributes}}]
            public readonly partial record struct Checked : ICborType
            {
                {{member}}public partial int Value { get; }
            }
            public readonly struct CheckedValidator : ICborValidator<Checked>
            {
                public bool Validate(Checked value) => value.Value >= 0;
            }
            """).GetType(name + ".Checked", throwOnError: true)!;
        MethodInfo read = type.GetMethod("Read", [typeof(ReadOnlyMemory<byte>)])!;
        _ = read.Invoke(null, [new ReadOnlyMemory<byte>(Convert.FromHexString(valid))]);
        TargetInvocationException exception = Assert.Throws<TargetInvocationException>(() =>
            read.Invoke(null, [new ReadOnlyMemory<byte>(Convert.FromHexString(invalid))]));
        Assert.Equal("validation failed", Assert.IsType<CborValidationException>(exception.InnerException).Actual);
    }

    // A [CborConstr] type without an index runs its validator once ConstrIndex is set.
    [Fact]
    public void ConstructorWithoutAnIndexValidatesAfterItsIndexIsSet()
    {
        Type type = CompileCollectionProbe("ConstrValidatorProbe", """
            [CborSerializable, CborConstr]
            public partial record AnyConstr([CborOrder(0)] List<long> Fields) : CborRecord;
            public readonly struct AnyConstrValidator : ICborValidator<AnyConstr>
            {
                public bool Validate(AnyConstr value) => value.ConstrIndex == 1;
            }
            """).GetType("ConstrValidatorProbe.AnyConstr", throwOnError: true)!;
        MethodInfo read = type.GetMethod("Read", [typeof(ReadOnlyMemory<byte>)])!;
        Assert.Equal(1UL, Assert.IsAssignableFrom<ICborType>(read.Invoke(null, [new ReadOnlyMemory<byte>(Convert.FromHexString("D87A80"))])).ConstrIndex);
        TargetInvocationException exception = Assert.Throws<TargetInvocationException>(() =>
            read.Invoke(null, [new ReadOnlyMemory<byte>(Convert.FromHexString("D87980"))]));
        Assert.Equal("validation failed", Assert.IsType<CborValidationException>(exception.InnerException).Actual);
    }

    // A validator of another construction of a generic type is an error; one declared inside the type, of the type itself, runs.
    [Fact]
    public void ValidatorOfAnotherConstructionOfAGenericTypeIsAnError()
    {
        string source = """
            #nullable enable
            global using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace GenericValidatorProbe;
            [CborSerializable, CborList]
            public partial record Box<T>([CborOrder(0)] int Value) : CborRecord
            {
                public readonly struct Inside : ICborValidator<Box<T>>
                {
                    public bool Validate(Box<T> value) => value.Value >= 0;
                }
            }
            public readonly struct Outside : ICborValidator<Box<int>>
            {
                public bool Validate(Box<int> value) => value.Value >= 0;
            }
            """;
        GeneratorDriverRunResult result = CreateDriver().RunGeneratorsAndUpdateCompilation(CreateCompilation("GenericValidatorProbe", source),
            out Compilation output, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CHCB015", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.Contains("'GenericValidatorProbe.Outside' checks 'GenericValidatorProbe.Box<int>', not the generic type 'GenericValidatorProbe.Box<T>'",
            diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        string generated = result.Results.Single().GeneratedSources.Single(static generatedSource =>
            generatedSource.HintName.StartsWith("GenericValidatorProbe.Box", StringComparison.Ordinal)).SourceText.ToString();
        Assert.Contains("Box<T>.Inside validator = new();", generated, StringComparison.Ordinal);
        Assert.DoesNotContain(output.GetDiagnostics(TestContext.Current.CancellationToken), static error => error.Severity == DiagnosticSeverity.Error);
    }

    // A second validator of one type is an error; the first by name runs, and an interface is no validator.
    [Fact]
    public void SecondValidatorOfOneTypeIsAnError()
    {
        string source = """
            global using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Serialization.Attributes;
            using Chrysalis.Codec.Types;
            namespace SecondValidatorProbe;
            [CborSerializable, CborList]
            public partial record Pair([CborOrder(0)] int Value) : CborRecord;
            public readonly struct First : ICborValidator<Pair>
            {
                public bool Validate(Pair value) => value.Value >= 0;
            }
            public readonly struct Second : ICborValidator<Pair>
            {
                public bool Validate(Pair value) => value.Value <= 9;
            }
            public interface IPairCheck : ICborValidator<Pair>;
            """;
        GeneratorDriverRunResult result = CreateDriver().RunGeneratorsAndUpdateCompilation(CreateCompilation("SecondValidatorProbe", source),
            out _, out _, cancellationToken: TestContext.Current.CancellationToken).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CHCB016", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.Contains("'SecondValidatorProbe.Second' is a second validator of 'SecondValidatorProbe.Pair' beside 'SecondValidatorProbe.First'",
            diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
