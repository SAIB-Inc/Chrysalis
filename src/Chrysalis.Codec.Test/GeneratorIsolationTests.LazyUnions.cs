using System.Globalization;
using System.Reflection;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Chrysalis.Codec.Test;

// The lazy union form, `[CborUnion(typeof(A), typeof(B))] [Union] partial struct`, and CborItemCursor.
// The snapshot sample is compiled with a probe class beside it; the probe runs in the loaded assembly, so it may use the generated internals.
public partial class GeneratorIsolationTests
{
    private const string LazyHeader = """
        global using System;
        global using System.Collections.Generic;
        global using System.Linq;
        using Chrysalis.Codec.Serialization;
        using Chrysalis.Codec.Serialization.Attributes;
        using Chrysalis.Codec.Types;
        namespace Snapshot;

        """;

    private const string LazySample = """
        using System.Runtime.CompilerServices;
        [CborSerializable, CborUnion(typeof(First), typeof(Second)), Union]
        public readonly partial struct Choice : ICborType;
        [CborSerializable, CborList]
        public readonly partial record struct First : ICborType
        {
            [CborOrder(0)] public partial int Era { get; }
            [CborOrder(1), CborUnionHint(nameof(Era), 1, typeof(Second))] public partial Choice Inner { get; }
        }
        [CborSerializable, CborMap]
        public readonly partial record struct Second : ICborType
        {
            [CborProperty(0)] public partial int Number { get; }
            [CborProperty(1)] public partial string Text { get; }
        }
        """;

    private const string LazyRowsProbe = """

        [CborSerializable, CborList]
        public partial record Holder([CborOrder(0)] int Era, [CborOrder(1), CborUnionHint(nameof(Era), 1, typeof(Second))] Choice Inner) : CborRecord;
        public static class Probe
        {
            public static int All(Choice value) => value switch { First => 1, Second => 2, null => 0 };
            public static int Missing(Choice value) => value switch { First => 1, null => 0 };
            public static int MissingViews(Choice value) => value.Views switch { Second => 2, null => 0 };
            private static string Mode(bool view) => view ? "v" : "i";
            public static string Modes(string listHex, string mapHex)
            {
                _ = Choice.Read(Convert.FromHexString(listHex)).TryGetValue(out First matched);
                _ = Choice.Read(Convert.FromHexString(mapHex)).TryGetValue(out Second view);
                _ = Choice.Read(Convert.FromHexString(listHex)).Views.TryGetValue(out First forced);
                return Mode(matched._isView) + Mode(view._isView) + Mode(forced._isView);
            }
            public static string Values(string listHex)
            {
                _ = Choice.Read(Convert.FromHexString(listHex)).TryGetValue(out First first);
                _ = first.Inner.TryGetValue(out Second second);
                return $"{first.Era}|{second.Number}|{second.Text}|{second == Second.Read(second.Raw)}";
            }
            public static string Indefinite(string mapHex)
            {
                _ = Choice.Read(Convert.FromHexString(mapHex)).TryGetValue(out Second view);
                return view.IsIndefinite.ToString();
            }
            public static string Defaults()
            {
                Choice none = default;
                return $"{none.HasValue}|{none.TryGetValue(out First _)}|{none.TryGetValue(out Second _)}|{none.Value is null}|{none}";
            }
            public static string Equality(string hex)
            {
                byte[] bytes = Convert.FromHexString(hex);
                Choice a = Choice.Read(bytes);
                Choice sameBytes = Choice.Read(bytes);
                Choice copy = Choice.Read(Convert.FromHexString(hex));
                Choice first = new(default(First));
                Choice second = new(default(Second));
                return $"{a == sameBytes}|{a.Equals(a.Views)}|{a.GetHashCode() == a.Views.GetHashCode()}|{a == copy}|{first == second}|{first == new Choice(default(First))}";
            }
            public static string Wrap(string hex, byte kind)
            {
                Choice wrapped = new(kind, Convert.FromHexString(hex));
                return wrapped.HasValue + "|" + wrapped.Views.HasValue;
            }
            public static string Hinted(string hex)
            {
                _ = Choice.Read(Convert.FromHexString(hex)).TryGetValue(out First first);
                return Hint(first.Inner);
            }
            public static string HintedClass(string hex) => Hint(Holder.Read(Convert.FromHexString(hex)).Inner);
            private static string Hint(Choice inner)
            {
                _ = inner.TryGetValue(out Second second);
                return $"{second._isView}|{second.Number}";
            }
        }
        """;

    // The one case whose own generated code does not compile (a text key), so it is declared only in the row that expects it to be refused.
    private const string LazyTexty = "[CborSerializable, CborMap] public readonly partial record struct Texty : ICborType { [CborProperty(\"a\")] public partial int Value { get; } }";

    private const string LazyValidated = """
        using System.Runtime.CompilerServices;
        [CborSerializable, CborUnion(typeof(Checked), typeof(Plain)), Union]
        public readonly partial struct Pick : ICborType;
        [CborSerializable, CborList]
        public readonly partial record struct Checked : ICborType
        {
            [CborOrder(0)] public partial int Value { get; }
        }
        public readonly struct CheckedValidator : ICborValidator<Checked>
        {
            public bool Validate(Checked value) => value.Value >= 0;
        }
        [CborSerializable, CborMap]
        public readonly partial record struct Plain : ICborType
        {
            [CborProperty(0)] public partial int Number { get; }
        }
        public static class Probe
        {
            public static string Wrap(string hex) => new Pick((byte)1, Convert.FromHexString(hex)).HasValue.ToString();
            public static string Read(string hex) => Checked.Read(Convert.FromHexString(hex)).Value.ToString();
        }
        """;

    private const string LazyCursorProbe = """
        namespace CursorProbe;
        public static class Probe
        {
            public static string Items(string hex, bool mapItems)
            {
                Chrysalis.Codec.Serialization.CborItemCursor cursor = new(Convert.FromHexString(hex), mapItems, "Probe");
                string result = "";
                while (cursor.MoveNext())
                {
                    result += Convert.ToHexString(cursor.Current.Span) + "|";
                }
                return result;
            }
        }
        """;

    private static readonly Lazy<LazyBuild> LazyRows = new(static () => LazyCompile("LazyRows", LazyHeader + LazySample + "\n" + LazyRowsProbe));
    private static readonly Lazy<LazyBuild> LazyChecked = new(static () => LazyCompile("LazyChecked", LazyHeader + LazyValidated));
    private static readonly Lazy<LazyBuild> LazyCursor = new(static () => LazyCompile("LazyCursor", "global using System;\n" + LazyCursorProbe));

    [Fact]
    public Task LazyUnionSnapshot() => VerifySource(LazySample);

    // The form is bound: an IUnion of 24 bytes with HasValue, one public TryGetValue per case and an internal Views.
    [Fact]
    public void LazyUnionFormIsBound()
    {
        Type union = LazyRows.Value.Assembly.GetType("Snapshot.Choice", throwOnError: true)!;
        Assert.True(typeof(System.Runtime.CompilerServices.IUnion).IsAssignableFrom(union));
        Assert.Equal(typeof(bool), Assert.IsAssignableFrom<PropertyInfo>(union.GetProperty("HasValue", BindingFlags.Public | BindingFlags.Instance)).PropertyType);
        Assert.Equal(["First", "Second"], [.. union.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(static method => method.Name == "TryGetValue")
            .Select(static method => method.GetParameters().Single().ParameterType.GetElementType()!.Name).Order(StringComparer.Ordinal)]);
        _ = Assert.IsAssignableFrom<PropertyInfo>(union.GetProperty("Views", BindingFlags.NonPublic | BindingFlags.Instance));
        Assert.Equal(24, (int)typeof(System.Runtime.CompilerServices.Unsafe).GetMethod("SizeOf")!.MakeGenericMethod(union).Invoke(null, null)!);
    }

    // A `switch` over the union is complete with every case and CS8509 without one, also through Views;
    // the complete switch calls TryGetValue of each case and never reads Value (no box).
    [Fact]
    public void LazyUnionSwitchUsesEachTryGetValueAndAMissingCaseIsCS8509()
    {
        LazyBuild build = LazyRows.Value;
        Assert.Equal(["Missing", "MissingViews"], [.. build.Warnings("CS8509").Select(static line => line.Contains("MissingViews", StringComparison.Ordinal) ? "MissingViews" : "Missing").Order(StringComparer.Ordinal)]);
        Type union = build.Assembly.GetType("Snapshot.Choice", throwOnError: true)!;
        MethodInfo all = build.Assembly.GetType("Snapshot.Probe", throwOnError: true)!.GetMethod("All")!;
        foreach (MethodInfo tryGet in union.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(static method => method.Name == "TryGetValue"))
        {
            Assert.True(LazyCalls(all, tryGet), tryGet.ToString());
        }
        Assert.False(LazyCalls(all, union.GetProperty("Value")!.GetMethod!));
    }

    // In a union with a map case every case is a view at TryGetValue, and Views gives a view too.
    [Fact]
    public void LazyUnionWithAMapCaseGivesEveryCaseAsAView()
    {
        Assert.Equal("vvv", LazyRun(LazyRows.Value.Assembly, "Probe", "Modes", "8201A20001016161", "A20001016161"));
        Assert.Equal("1|1|a|True", LazyRun(LazyRows.Value.Assembly, "Probe", "Values", "8201A20001016161"));
        Assert.Equal("True", LazyRun(LazyRows.Value.Assembly, "Probe", "Indefinite", "BF0001016161FF"));
        Assert.Equal("False", LazyRun(LazyRows.Value.Assembly, "Probe", "Indefinite", "A20001016161"));
    }

    // Default, equality by case number and slice identity (the view bit ignored), ToString.
    [Fact]
    public void LazyUnionDefaultAndEquality()
    {
        Assert.Equal("False|False|False|True|Choice(default)", LazyRun(LazyRows.Value.Assembly, "Probe", "Defaults"));
        Assert.Equal("True|True|True|False|False|True", LazyRun(LazyRows.Value.Assembly, "Probe", "Equality", "A20001016161"));
    }

    // A hinted member is wrapped under its case number and the case is not read: the map repeats key 0, which a read of the case refuses and a view does not.
    [Theory]
    [InlineData("Hinted")]
    [InlineData("HintedClass")]
    public void LazyUnionHintedMemberIsWrappedWithoutReadingTheCase(string method) =>
        Assert.Equal("True|1", LazyRun(LazyRows.Value.Assembly, "Probe", method, "8201" + "A200010002"));

    // A member that may be null and carries a hint reads a nil slice as null, whichever case the hint names.
    [Fact]
    public void LazyHintedMemberThatMayBeNullReadsNilAsNull()
    {
        Assembly assembly = LazyCompile("LazyNilHint", LazyHeader + """
            #nullable enable
            [CborSerializable, CborList] public readonly partial record struct Holder : ICborType
            {
                [CborOrder(0)] public partial int Kind { get; }
                [CborOrder(1), CborUnionHint(nameof(Kind), 0, typeof(Number))] public partial IValue? Item { get; }
            }
            [CborSerializable, CborUnion] public partial interface IValue : ICborType;
            [CborSerializable] public readonly partial record struct Number : IValue { public partial int Item { get; } }
            public static class Probe
            {
                public static string Item(string hex) => Holder.Read(Convert.FromHexString(hex)).Item is null ? "null" : "value";
            }
            """).Assembly;
        Assert.Equal("null|null", LazyRun(assembly, "Probe", "Item", "8200F6") + "|" + LazyRun(assembly, "Probe", "Item", "8201F6"));
    }

    // A fixed-index constructor class on a base of its own, whose index property has a setter, reads its own index.
    [Fact]
    public void AFixedIndexConstructorClassOnItsOwnBaseReadsItsIndex()
    {
        Assembly assembly = LazyCompile("LazyOwnBase", LazyHeader + """
            public abstract record OwnBase : ICborType
            {
                public ReadOnlyMemory<byte> Raw { get; set; }
                public ulong ConstrIndex { get; set; }
                public bool IsIndefinite { get; set; }
            }
            [CborSerializable, CborConstr(3)] public partial record OwnCase([CborOrder(0)] int Value) : OwnBase;
            public static class Probe
            {
                public static string Index(string hex) => OwnCase.Read(Convert.FromHexString(hex)).ConstrIndex.ToString();
            }
            """).Assembly;
        Assert.Equal("3", LazyRun(assembly, "Probe", "Index", "D87C8105"));
    }

    // The write check repeats the call UnionEmitter makes for a keyword union; this row fails when the two texts drift apart.
    [Fact]
    public void LazyWriteChecksEachCaseAsAKeywordUnionDoes()
    {
        LazyBuild build = LazyCompile("LazyDrift", LazyHeader + """
            using System.Runtime.CompilerServices;
            [CborSerializable, CborList, CborIndex(3)] public readonly partial record struct Indexed : ICborType { [CborOrder(0)] public partial int Value { get; } [CborOrder(1)] public partial int? More { get; } }
            [CborSerializable, CborMap] public readonly partial record struct Keyed : ICborType { [CborProperty(0)] public partial int Value { get; } }
            [CborSerializable, CborUnion] public readonly partial union Keyword(Indexed, Keyed) : ICborType;
            [CborSerializable, CborUnion(typeof(Indexed), typeof(Keyed)), Union] public readonly partial struct Lazy : ICborType;
            """);
        Assert.Empty(build.Errors);
        string Checks(string union) => string.Join('|', build.Run.Results.Single().GeneratedSources.Single(source => source.HintName == $"Snapshot.{union}.Serializer.g.cs").SourceText.ToString()
            .Split('\n').Where(line => line.Contains("CheckCase(", StringComparison.Ordinal)).Select(line => line.Split('"')[2].Trim()));
        Assert.Equal(", 3, 1, 2, null);|);", Checks("Keyword"));
        Assert.Equal(Checks("Keyword"), Checks("Lazy"));
    }

    // The wrap checks a list case's definite item count (2 to 2 for First) and nothing else; an indefinite header and a map case pass.
    [Theory]
    [InlineData("8201A0", 1, "")]
    [InlineData("9F0100FF", 1, "")]
    [InlineData("A0", 2, "")]
    [InlineData("83010000", 1, "3")]
    [InlineData("8101", 1, "1")]
    public void LazyUnionWrapChecksTheItemCount(string hex, byte kind, string refusedCount)
    {
        ArgumentNullException.ThrowIfNull(refusedCount);
        if (refusedCount.Length == 0)
        {
            Assert.Equal("True|True", LazyRun(LazyRows.Value.Assembly, "Probe", "Wrap", hex, kind));
            return;
        }
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => LazyRun(LazyRows.Value.Assembly, "Probe", "Wrap", hex, kind));
        Assert.Equal(("Snapshot.Choice", "2 to 2 items", refusedCount, 0), (error.TypePath, error.Expected, error.Actual, error.Offset));
    }

    // The wrap runs the case's validator through __ValidateView and refuses with what the case's Read throws.
    [Fact]
    public void LazyUnionValidateViewThrowsWhatReadThrows()
    {
        Assembly assembly = LazyChecked.Value.Assembly;
        Assert.Equal("True", LazyRun(assembly, "Probe", "Wrap", "8100"));
        CborValidationException view = Assert.Throws<CborValidationException>(() => LazyRun(assembly, "Probe", "Wrap", "8120"));
        CborValidationException read = Assert.Throws<CborValidationException>(() => LazyRun(assembly, "Probe", "Read", "8120"));
        Assert.Equal(("Snapshot.Checked", "validation failed", 2), (view.TypePath, view.Actual, view.Offset));
        Assert.Equal((read.TypePath, read.Expected, read.Actual, read.Offset), (view.TypePath, view.Expected, view.Actual, view.Offset));
    }

    // The new diagnostic, CHCB009, for a class case, a case with a field, a text-keyed map, a tagged case, a reserved name and 128 cases;
    // the last row is the control: two good cases build with no diagnostic.
    [Theory]
    [InlineData("typeof(ClassCase)", "", "CHCB009")]
    [InlineData("typeof(Stateful)", "", "CHCB009")]
    [InlineData("typeof(Texty)", "", "CHCB009")]
    [InlineData("typeof(Tagged)", "", "CHCB009")]
    [InlineData("typeof(Item)", "public bool HasValue => true;", "CHCB009")]
    [InlineData("typeof(Item)", "public int Detach() => 1;", "CHCB009")]
    [InlineData("typeof(Item), typeof(Keyed)", "", "")]
    public void LazyUnionDeclarationDiagnostics(string cases, string member, string expectedId)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentNullException.ThrowIfNull(expectedId);
        LazyBuild build = LazyCompile("LazyDiagnostics", LazyHeader + $$"""
            using System.Runtime.CompilerServices;
            [CborSerializable, CborList] public readonly partial record struct Item : ICborType { [CborOrder(0)] public partial int Value { get; } }
            [CborSerializable, CborMap] public readonly partial record struct Keyed : ICborType { [CborProperty(0)] public partial int Value { get; } }
            {{(cases.Contains("Texty", StringComparison.Ordinal) ? LazyTexty : "")}}
            [CborSerializable, CborList] public readonly partial record struct Stateful : ICborType { public readonly int Count; [CborOrder(0)] public partial int Value { get; } }
            [CborSerializable, CborList] public partial record ClassCase([CborOrder(0)] int Value) : CborRecord;
            [CborSerializable, CborList, CborTag(24)] public readonly partial record struct Tagged : ICborType { [CborOrder(0)] public partial int Value { get; } }
            [CborSerializable, CborUnion({{cases}}), Union] public readonly partial struct Bad : ICborType { {{member}} }
            """);
        LazyAssertDiagnostic(build, expectedId);
    }

    [Fact]
    public void LazyUnionOf128CasesIsRefused()
    {
        string[] names = [.. Enumerable.Range(0, 128).Select(static i => "C" + i.ToString(CultureInfo.InvariantCulture))];
        string cases = string.Concat(names.Select(static name => $"[CborSerializable, CborList] public readonly partial record struct {name} : ICborType {{ [CborOrder(0)] public partial int Value {{ get; }} }}\n"));
        string union = $"[CborSerializable, CborUnion({string.Join(", ", names.Select(static name => $"typeof({name})"))}), Union] public readonly partial struct Bad : ICborType;";
        LazyAssertDiagnostic(LazyCompile("LazyTooMany", LazyHeader + "using System.Runtime.CompilerServices;\n" + cases + union), "CHCB009");
    }

    // The cursor steps over the items of a list and gives each item's exact bytes; with map items it refuses a repeated key (0 to 63).
    [Theory]
    [InlineData("83" + "0A" + "6161" + "820102", false, "0A|6161|820102|")]
    [InlineData("9F" + "0A" + "6161" + "FF", false, "0A|6161|")]
    [InlineData("80", false, "")]
    [InlineData("9FFF", false, "")]
    [InlineData("D90102" + "82" + "0102", false, "01|02|")]
    [InlineData("82" + "A10001" + "A200010102", true, "A10001|A200010102|")]
    [InlineData("82" + "BF0001FF" + "A0", true, "BF0001FF|A0|")]
    [InlineData("81" + "A200010002", false, "A200010002|")]
    [InlineData("81" + "A2184001184002", true, "A2184001184002|")]
    public void CursorStepsOverTheItems(string hex, bool mapItems, string expected) =>
        Assert.Equal(expected, LazyRun(LazyCursor.Value.Assembly, "CursorProbe.Probe", "Items", hex, mapItems));

    [Theory]
    [InlineData("", false, "array")]
    [InlineData("A0", false, "array")]
    [InlineData("D81881" + "01", false, "array or set tag 258")]
    [InlineData("83" + "0A", false, "")]
    [InlineData("9F" + "01", false, "end of indefinite array")]
    [InlineData("81" + "A200010002", true, "unique field key")]
    [InlineData("81" + "01", true, "")]
    [InlineData("81" + "BF0001", true, "")]
    public void CursorFailuresAreCborDecodeExceptions(string hex, bool mapItems, string expectedPart)
    {
        CborDecodeException error = Assert.Throws<CborDecodeException>(() => LazyRun(LazyCursor.Value.Assembly, "CursorProbe.Probe", "Items", hex, mapItems));
        Assert.Contains(expectedPart, error.Expected, StringComparison.Ordinal);
    }

    // A deep shape: one item nested 16,053 levels is stepped over without recursion.
    [Fact]
    public void CursorSkipsADeeplyNestedItem()
    {
        string deep = string.Concat(Enumerable.Repeat("81", 16_053)) + "00";
        Assert.Equal(deep + "|", LazyRun(LazyCursor.Value.Assembly, "CursorProbe.Probe", "Items", "81" + deep, false));
        _ = Assert.Throws<CborDecodeException>(() => LazyRun(LazyCursor.Value.Assembly, "CursorProbe.Probe", "Items", "81" + deep[..^2], false));
    }

    // The cursor refuses a list header as CborList does: the same Expected and Offset, or neither refuses.
    [Theory]
    [InlineData("")]
    [InlineData("A0")]
    [InlineData("D81881" + "01")]
    [InlineData("D90102" + "8101")]
    public void CursorRefusesAHeaderAsCborListDoes(string hex)
    {
        CborDecodeException? list = Record.Exception(() => CborList<int>.Read(Convert.FromHexString(hex))) as CborDecodeException;
        CborDecodeException? cursor = Record.Exception(() => LazyRun(LazyCursor.Value.Assembly, "CursorProbe.Probe", "Items", hex, false)) as CborDecodeException;
        Assert.Equal((list?.Expected, list?.Offset), (cursor?.Expected, cursor?.Offset));
    }

    private static LazyBuild LazyCompile(string name, string source)
    {
        CSharpCompilation input = CreateCompilation(name, source);
        GeneratorDriverRunResult run = CreateDriver().RunGeneratorsAndUpdateCompilation(input, out Compilation output, out _, cancellationToken: CancellationToken.None).GetRunResult();
        return new(run, output, input);
    }

    private static void LazyAssertDiagnostic(LazyBuild build, string expectedId)
    {
        if (expectedId.Length == 0)
        {
            Assert.Empty(build.Run.Diagnostics);
            Assert.Empty(build.Errors);
            return;
        }
        Diagnostic diagnostic = Assert.Single(build.Run.Diagnostics, reported => reported.Id == expectedId);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        Assert.DoesNotContain(build.Run.Results.Single().GeneratedSources, source => source.HintName.StartsWith("Snapshot.Bad.", StringComparison.Ordinal));
    }

    // Runs `Probe.<method>(args)` of a loaded assembly and gives back what it throws as itself.
    private static string LazyRun(Assembly assembly, string type, string method, params object[] args)
    {
        try
        {
            return (string)assembly.GetType(type.Contains('.', StringComparison.Ordinal) ? type : "Snapshot." + type, throwOnError: true)!.GetMethod(method)!.Invoke(null, args)!;
        }
        catch (TargetInvocationException error)
        {
            throw error.InnerException!;
        }
    }

    // True when the method body has a call or callvirt of the callee (compared by metadata token, both in the same module).
    private static bool LazyCalls(MethodInfo caller, MethodInfo callee)
    {
        byte[] il = caller.GetMethodBody()!.GetILAsByteArray()!;
        byte[] token = BitConverter.GetBytes(callee.MetadataToken);
        for (int i = 0; i + 4 < il.Length; i++)
        {
            bool call = il[i] is 0x28 or 0x6F;
            if (call && il.AsSpan(i + 1, 4).SequenceEqual(token))
            {
                return true;
            }
        }
        return false;
    }

    private sealed class LazyBuild(GeneratorDriverRunResult run, Compilation output, CSharpCompilation input)
    {
        public GeneratorDriverRunResult Run { get; } = run;

        public IEnumerable<Diagnostic> Errors => output.GetDiagnostics(cancellationToken: CancellationToken.None).Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        // The source line of each diagnostic with the id.
        public IEnumerable<string> Warnings(string id) => output.GetDiagnostics(cancellationToken: CancellationToken.None).Where(diagnostic => diagnostic.Id == id)
            .Select(static diagnostic => diagnostic.Location.SourceTree!.GetText(CancellationToken.None).Lines[diagnostic.Location.GetLineSpan().StartLinePosition.Line].ToString());

        // The compiled assembly, built once; generator and compiler errors fail the row that asks for it.
        public Assembly Assembly => field ??= Assembly.Load(EmitUnionProbe(input));
    }
}
