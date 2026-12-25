using System.Globalization;
using System.Reflection;
using System.Text;
using Chrysalis.Codec.CodeGen.Blueprint;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    [Fact]
    public Task BlueprintCborVectorsSnapshot() => VerifyBlueprint("cbor-vectors.json",
        "5d05ad8fd7c7c8b99ad3de76d4cee08a74361ed1643f6e6b30d3d2dd9e692c0e");

    [Fact]
    public Task BlueprintAiken079Snapshot() => VerifyBlueprint("aiken-079.json",
        "d16fe3c26103477880c4409e465cc1020f788f16ec79f4f0252c5870133e8085");

    [Fact]
    public void BlueprintLocalPlutusNamesAndOpaqueSdkDataRoundTrip()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "collision" },
              "definitions": {
                "PlutusData": { "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [] }] },
                "PlutusBool": { "anyOf": [{ "dataType": "constructor", "index": 1, "fields": [] }] },
                "PlutusBigInt": { "anyOf": [{ "dataType": "constructor", "index": 2, "fields": [] }] },
                "Holder": { "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [
                  { "title": "localData", "$ref": "#/definitions/PlutusData" },
                  { "title": "localBool", "$ref": "#/definitions/PlutusBool" },
                  { "title": "localInteger", "$ref": "#/definitions/PlutusBigInt" },
                  { "title": "opaque" }
                ] }] }
              }
            }
            """;
        const string consumer = """
            global using System;

            namespace Collision.Blueprint;
            public static class Probe
            {
                public static byte[] RoundTrip()
                {
                    Holder built = Holder.Create(PlutusData.Create(), PlutusBool.Create(), PlutusBigInt.Create(),
                        global::Chrysalis.Codec.Types.Cardano.Core.Common.PlutusUint64.Create(5));
                    Holder read = Holder.Read(built.Raw);
                    return Holder.Create(read.LocalData, read.LocalBool, read.LocalInteger, read.Opaque).Raw.ToArray();
                }
            }
            """;
        GeneratorDriver driver = CreateBlueprintDriver("collision.json", blueprint).RunGeneratorsAndUpdateCompilation(
            CreateCompilation("BlueprintCollision", consumer), out Compilation output, out _, cancellationToken: CancellationToken.None);
        Assert.Empty(driver.GetRunResult().Diagnostics);
        using MemoryStream image = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = output.Emit(image, cancellationToken: CancellationToken.None);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        Type probe = Assembly.Load(image.ToArray()).GetType("Collision.Blueprint.Probe", throwOnError: true)!;
        byte[] actual = Assert.IsType<byte[]>(probe.GetMethod("RoundTrip")!.Invoke(null, null));
        Assert.Equal(Convert.FromHexString("D8799FD87980D87A80D87B8005FF"), actual);
    }

    // #262: a record class generated from a blueprint writes an edit, as one declared in source does.
    [Fact]
    public void BlueprintRecordWritesAnEdit()
    {
        const string blueprint = /*lang=json,strict*/ """
            { "preamble": { "title": "edit" }, "definitions": { "Holder": { "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [{ "title": "opaque" }] }] } } }
            """;
        const string consumer = """
            global using System;
            using Chrysalis.Codec.Types.Cardano.Core.Common;

            namespace Edit.Blueprint;
            public static class Probe
            {
                public static byte[] Edit()
                {
                    System.Buffers.ArrayBufferWriter<byte> output = new();
                    Holder.Write(output, Holder.Create(PlutusUint64.Create(5)) with { Opaque = PlutusUint64.Create(6) });
                    return output.WrittenSpan.ToArray();
                }
            }
            """;
        _ = CreateBlueprintDriver("edit.json", blueprint).RunGeneratorsAndUpdateCompilation(
            CreateCompilation("BlueprintEdit", consumer), out Compilation output, out _, cancellationToken: CancellationToken.None);
        using MemoryStream image = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = output.Emit(image, cancellationToken: CancellationToken.None);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        Type probe = Assembly.Load(image.ToArray()).GetType("Edit.Blueprint.Probe", throwOnError: true)!;
        Assert.Equal(Convert.FromHexString("D8799F06FF"), Assert.IsType<byte[]>(probe.GetMethod("Edit")!.Invoke(null, null)));
    }

    [Fact]
    public void BlueprintValidatorWithParametersWithoutTxWarnsAndKeepsOnlyItsCode()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "params", "plutusVersion": "v3" },
              "validators": [
                {
                  "title": "vault.vault.spend",
                  "parameters": [{ "title": "_owner", "schema": { "$ref": "#/definitions/ByteArray" } }],
                  "compiledCode": "4701000022220011",
                  "hash": "f630ed7a34084de8bd767d21f345c42e35b5a25165e5aba335c33766"
                },
                {
                  "title": "open.open.spend",
                  "compiledCode": "4701000022220011",
                  "hash": "f630ed7a34084de8bd767d21f345c42e35b5a25165e5aba335c33766"
                }
              ],
              "definitions": { "ByteArray": { "dataType": "bytes" } }
            }
            """;
        GeneratorDriver driver = CreateBlueprintDriver("params.json", blueprint).RunGeneratorsAndUpdateCompilation(
            CreateCompilation("BlueprintWithoutTx", ""), out Compilation output, out _, cancellationToken: CancellationToken.None);
        Diagnostic warning = Assert.Single(driver.GetRunResult().Diagnostics);
        Assert.Equal("BLUEPRINT003", warning.Id);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal("params.json", warning.Location.GetLineSpan().Path);
        Assert.Contains("vault.vault.spend", warning.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        INamedTypeSymbol? vault = output.GetTypeByMetadataName("Params.Blueprint.VaultVaultSpend");
        Assert.NotNull(vault);
        Assert.Equal(["CompiledCode", "PlutusVersion"], [.. vault.GetMembers().Select(static member => member.Name)]);
        using MemoryStream image = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = output.Emit(image, cancellationToken: CancellationToken.None);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
    }

    [Fact]
    public void BlueprintOptionOfIntAndNestedOptionKeepTheirBytes()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "nest", "description": "Hand-made test data, not compiler output: an Int option and an option of that option in one record" },
              "definitions": {
                "Int": { "dataType": "integer" },
                "Option<Int>": { "title": "Option", "anyOf": [
                  { "title": "Some", "dataType": "constructor", "index": 0, "fields": [{ "$ref": "#/definitions/Int" }] },
                  { "title": "None", "dataType": "constructor", "index": 1, "fields": [] }
                ] },
                "Option<Option<Int>>": { "title": "Option", "anyOf": [
                  { "title": "Some", "dataType": "constructor", "index": 0, "fields": [{ "$ref": "#/definitions/Option<Int>" }] },
                  { "title": "None", "dataType": "constructor", "index": 1, "fields": [] }
                ] },
                "Holder": { "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [
                  { "title": "amount", "$ref": "#/definitions/Option<Int>" },
                  { "title": "nested", "$ref": "#/definitions/Option<Option<Int>>" }
                ] }] }
              }
            }
            """;
        const string consumer = """
            global using System;
            using Chrysalis.Codec.Types;
            using Chrysalis.Codec.Types.Cardano.Core.Common;

            namespace Nest.Blueprint;
            public static class Probe
            {
                public static string[] RoundTrip()
                {
                    CborOption<PlutusBigInt> some = Some<PlutusBigInt>.Create(PlutusInt.Create(5));
                    CborOption<PlutusBigInt> none = None<PlutusBigInt>.Create();
                    Holder[] built =
                    [
                        Holder.Create(some, Some<CborOption<PlutusBigInt>>.Create(none)),
                        Holder.Create(none, None<CborOption<PlutusBigInt>>.Create()),
                        Holder.Create(some, Some<CborOption<PlutusBigInt>>.Create(some)),
                    ];
                    string[] hex = new string[built.Length * 2];
                    for (int i = 0; i < built.Length; i++)
                    {
                        Holder read = Holder.Read(built[i].Raw);
                        hex[2 * i] = Convert.ToHexString(built[i].Raw.Span);
                        hex[(2 * i) + 1] = Convert.ToHexString(Holder.Create(read.Amount, read.Nested).Raw.Span);
                    }
                    return hex;
                }
            }
            """;

        // Hand-made expected bytes, not Aiken output: Plutus data framing, Some = constructor 0 (D879) with indefinite fields (9F..FF),
        // None = constructor 1 with no fields (D87A80); each record is written by Create, then read and written again from what was read.
        string[] expected =
        [
            "D8799FD8799F05FFD8799FD87A80FFFF", "D8799FD8799F05FFD8799FD87A80FFFF",
            "D8799FD87A80D87A80FF", "D8799FD87A80D87A80FF",
            "D8799FD8799F05FFD8799FD8799F05FFFFFF", "D8799FD8799F05FFD8799FD8799F05FFFFFF",
        ];
        Assert.Equal(expected, RunBlueprintProbe("nest.json", blueprint, consumer, "Nest.Blueprint.Probe"));
    }

    [Fact]
    public void BlueprintNonOrdinalIndexKeepsItsTagBothWays()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "far-index", "description": "Hand-made test data, not compiler output: a union whose constructors have the indices 3 and 9, not 0 and 1" },
              "definitions": {
                "Int": { "dataType": "integer" },
                "Move": { "title": "Move", "anyOf": [
                  { "title": "Low", "dataType": "constructor", "index": 3, "fields": [{ "title": "amount", "$ref": "#/definitions/Int" }] },
                  { "title": "High", "dataType": "constructor", "index": 9, "fields": [{ "title": "amount", "$ref": "#/definitions/Int" }] }
                ] }
              }
            }
            """;
        const string consumer = """
            global using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Types.Cardano.Core.Common;

            namespace FarIndex.Blueprint;
            public static class Probe
            {
                public static string[] RoundTrip()
                {
                    Low low = Low.Create(PlutusInt.Create(5));
                    High high = High.Create(PlutusInt.Create(5));
                    return [Convert.ToHexString(low.Raw.Span), Convert.ToHexString(Low.Create(((Low)CborSerializer.Deserialize<IMove>(low.Raw)).Amount).Raw.Span),
                        Convert.ToHexString(high.Raw.Span), Convert.ToHexString(High.Create(((High)CborSerializer.Deserialize<IMove>(high.Raw)).Amount).Raw.Span)];
                }
            }
            """;

        // Hand-made expected bytes, not Aiken output: constructor i is the tag 121 + i for i up to 6 and 1280 + i - 7 above, so index 3 is the tag
        // 124 (D87C) and index 9 the tag 1282 (D90502); each case is written by Create, then read back as its union and written again.
        string[] expected = ["D87C9F05FF", "D87C9F05FF", "D905029F05FF", "D905029F05FF"];
        Assert.Equal(expected, RunBlueprintProbe("far-index.json", blueprint, consumer, "FarIndex.Blueprint.Probe"));
    }

    [Fact]
    public void BlueprintUnboundedIntegerKeepsItsBytes()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "big-int", "description": "Hand-made test data, not compiler output: a record that holds one unbounded integer" },
              "definitions": {
                "Int": { "dataType": "integer" },
                "Holder": { "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [{ "title": "amount", "$ref": "#/definitions/Int" }] }] }
              }
            }
            """;
        const string consumer = """
            global using System;
            using Chrysalis.Codec.Types.Cardano.Core.Common;

            namespace BigInt.Blueprint;
            public static class Probe
            {
                public static string[] RoundTrip()
                {
                    byte[] magnitude = Convert.FromHexString("010000000000000000");
                    Holder up = Holder.Create(new PlutusBigInt(PlutusBigUint.Create(magnitude)));
                    Holder down = Holder.Create(new PlutusBigInt(PlutusBigNint.Create(magnitude)));
                    return [Convert.ToHexString(up.Raw.Span), Convert.ToHexString(Holder.Create(Holder.Read(up.Raw).Amount).Raw.Span),
                        Convert.ToHexString(down.Raw.Span), Convert.ToHexString(Holder.Create(Holder.Read(down.Raw).Amount).Raw.Span)];
                }
            }
            """;

        // Hand-made expected bytes, not Aiken output: a nine-byte magnitude is a bignum, tag 2 (C2) up and tag 3 (C3) down, then the byte string
        // 49 01 00..00, in constructor 0 with indefinite fields (D8799F..FF); each record is written by Create, then read and written again.
        string[] expected =
        [
            "D8799FC249010000000000000000FF", "D8799FC249010000000000000000FF",
            "D8799FC349010000000000000000FF", "D8799FC349010000000000000000FF",
        ];
        Assert.Equal(expected, RunBlueprintProbe("big-int.json", blueprint, consumer, "BigInt.Blueprint.Probe"));
    }

    [Fact]
    public void BlueprintOptionalTitledTypeThatIsNotSomeNoneKeepsItsConstructors()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "optional-deadline", "description": "Hand-made test data, not compiler output: the schema of a type OptionalDeadline { NoDeadline Deadline(Int) }, titled Optional but not shaped Some/None" },
              "definitions": {
                "Int": { "dataType": "integer" },
                "deadline/OptionalDeadline": { "title": "OptionalDeadline", "anyOf": [
                  { "title": "NoDeadline", "dataType": "constructor", "index": 0, "fields": [] },
                  { "title": "Deadline", "dataType": "constructor", "index": 1, "fields": [{ "$ref": "#/definitions/Int" }] }
                ] }
              }
            }
            """;
        const string consumer = """
            global using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Types.Cardano.Core.Common;

            namespace OptionalDeadline.Blueprint;
            public static class Probe
            {
                public static string[] RoundTrip()
                {
                    byte[] none = CborSerializer.Serialize(NoDeadline.Create());
                    byte[] some = CborSerializer.Serialize(Deadline.Create(PlutusInt.Create(5)));
                    return [Convert.ToHexString(none), Convert.ToHexString(some),
                        CborSerializer.Deserialize<IOptionalDeadline>(none).GetType().Name,
                        CborSerializer.Deserialize<IOptionalDeadline>(some).GetType().Name];
                }
            }
            """;

        // Hand-made expected bytes, not Aiken output: NoDeadline = constructor 0 with no fields (D87980), Deadline 5 = constructor 1 with
        // indefinite fields holding the integer 5 (D87A9F05FF).
        string[] expected = ["D87980", "D87A9F05FF", "NoDeadline", "Deadline"];
        Assert.Equal(expected, RunBlueprintProbe("optional-deadline.json", blueprint, consumer, "OptionalDeadline.Blueprint.Probe"));
    }

    [Fact]
    public void BlueprintValidatorInSubFolderCompiles()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "sub-folder", "plutusVersion": "v3" },
              "validators": [{ "title": "dex/pool.pool.spend", "compiledCode": "4701000022220011", "hash": "f630ed7a34084de8bd767d21f345c42e35b5a25165e5aba335c33766" }]
            }
            """;
        const string consumer = """
            namespace SubFolder.Blueprint;
            public static class Probe
            {
                public static string[] RoundTrip() => [DexPoolPoolSpend.PlutusVersion];
            }
            """;
        Assert.Equal("v3", Assert.Single(RunBlueprintProbe("sub-folder.json", blueprint, consumer, "SubFolder.Blueprint.Probe")));
    }

    [Fact]
    public void BlueprintValidatorCompilesInANamespaceWithASystemOfItsOwn()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "acme/system", "plutusVersion": "v3" },
              "validators": [{ "title": "pool.pool.spend", "compiledCode": "4701000022220011", "hash": "f630ed7a34084de8bd767d21f345c42e35b5a25165e5aba335c33766" }]
            }
            """;
        Assert.NotNull(EmitBlueprintAssembly("BlueprintSystemPart", blueprint, out _).GetType("Acme.System.Blueprint.PoolPoolSpend"));
    }

    [Fact]
    public void BlueprintValidatorCompilesWithCodecOnly()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "codec-only", "plutusVersion": "v3" },
              "validators": [{ "title": "pool.pool.spend", "compiledCode": "4701000022220011", "hash": "f630ed7a34084de8bd767d21f345c42e35b5a25165e5aba335c33766" }]
            }
            """;
        CSharpCompilation compilation = CreateCompilation("BlueprintCodecOnly", "");
        GeneratorDriver driver = CreateBlueprintDriver("codec-only.json", blueprint).RunGeneratorsAndUpdateCompilation(
            compilation.RemoveReferences(compilation.References.Single(static reference => reference.Display!.EndsWith("Chrysalis.Wallet.dll", StringComparison.Ordinal))),
            out Compilation output, out _, cancellationToken: CancellationToken.None);
        Assert.Empty(driver.GetRunResult().Diagnostics);
        using MemoryStream image = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = output.Emit(image, cancellationToken: CancellationToken.None);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        INamedTypeSymbol? validator = output.GetTypeByMetadataName("CodecOnly.Blueprint.PoolPoolSpend");
        Assert.NotNull(validator);
        Assert.Equal(["CompiledCode", "Hash", "PlutusVersion", "Script"], [.. validator.GetMembers()
            .Where(static member => member.DeclaredAccessibility == Accessibility.Public && member.Kind != SymbolKind.Method)
            .Select(static member => member.Name)]);
    }

    private const string AcmeDexBlueprint = /*lang=json,strict*/ """
        {
          "preamble": { "title": "acme/dex" },
          "definitions": { "Holder": { "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [] }] } }
        }
        """;

    [Fact]
    public void BlueprintTitlesEqualIgnoringCaseBothGenerate()
    {
        string second = AcmeDexBlueprint.Replace("acme/dex", "acmed/ex", StringComparison.Ordinal);
        GeneratorDriver driver = CreateBlueprintDriver("first.json", AcmeDexBlueprint)
            .AddAdditionalTexts([new BlueprintText("second.json", second)])
            .RunGeneratorsAndUpdateCompilation(CreateCompilation("BlueprintTitles", ""), out Compilation output, out _, cancellationToken: CancellationToken.None);
        Assert.Empty(driver.GetRunResult().Diagnostics);
        Assert.NotNull(output.GetTypeByMetadataName("Acme.Dex.Blueprint.Holder"));
        Assert.NotNull(output.GetTypeByMetadataName("Acmed.Ex.Blueprint.Holder"));
    }

    [Fact]
    public void BlueprintTypeNamesDifferingOnlyByCaseRoundTrip()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "case-names" },
              "definitions": {
                "ByteArray": { "dataType": "bytes" },
                "a/NftDatum": { "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [{ "title": "payload", "$ref": "#/definitions/ByteArray" }] }] },
                "b/NFTDatum": { "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [{ "title": "payload", "$ref": "#/definitions/ByteArray" }] }] }
              }
            }
            """;
        const string consumer = """
            global using System;
            using Chrysalis.Codec.Types.Cardano.Core.Common;

            namespace CaseNames.Blueprint;
            public static class Probe
            {
                public static string[] RoundTrip()
                {
                    ANftDatum a = ANftDatum.Create(PlutusBoundedBytes.Create(new byte[] { 1 }));
                    BNFTDatum b = BNFTDatum.Create(PlutusBoundedBytes.Create(new byte[] { 2 }));
                    return [Convert.ToHexString(ANftDatum.Create(ANftDatum.Read(a.Raw).Payload).Raw.Span),
                        Convert.ToHexString(BNFTDatum.Create(BNFTDatum.Read(b.Raw).Payload).Raw.Span)];
                }
            }
            """;
        string[] expected = ["D8799F4101FF", "D8799F4102FF"];
        Assert.Equal(expected, RunBlueprintProbe("case-names.json", blueprint, consumer, "CaseNames.Blueprint.Probe"));
    }

    [Fact]
    public void BlueprintListOfRecordKeepsRecordName()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "list-names" },
              "definitions": {
                "ByteArray": { "dataType": "bytes" },
                "crashr/types/Payout": { "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [{ "title": "payload", "$ref": "#/definitions/ByteArray" }] }] },
                "List$crashr/types/Payout": { "dataType": "list", "items": { "$ref": "#/definitions/crashr~1types~1Payout" } }
              }
            }
            """;
        const string consumer = """
            global using System;
            using Chrysalis.Codec.Types.Cardano.Core.Common;

            namespace ListNames.Blueprint;
            public static class Probe
            {
                public static string[] RoundTrip()
                {
                    Payout p = Payout.Create(PlutusBoundedBytes.Create(new byte[] { 1 }));
                    return [Convert.ToHexString(Payout.Create(Payout.Read(p.Raw).Payload).Raw.Span)];
                }
            }
            """;
        string[] expected = ["D8799F4101FF"];
        Assert.Equal(expected, RunBlueprintProbe("list-names.json", blueprint, consumer, "ListNames.Blueprint.Probe"));
    }

    [Fact]
    public void BlueprintUnionConstructorsDifferingOnlyByCaseGetDistinctNames()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "case-ctors" },
              "definitions": {
                "ByteArray": { "dataType": "bytes" },
                "Choice": { "anyOf": [
                  { "title": "Foo", "dataType": "constructor", "index": 0, "fields": [{ "title": "payload", "$ref": "#/definitions/ByteArray" }] },
                  { "title": "FOO", "dataType": "constructor", "index": 1, "fields": [{ "title": "payload", "$ref": "#/definitions/ByteArray" }] }
                ] }
              }
            }
            """;
        const string consumer = """
            global using System;
            using Chrysalis.Codec.Types.Cardano.Core.Common;

            namespace CaseCtors.Blueprint;
            public static class Probe
            {
                public static string[] RoundTrip()
                {
                    ChoiceFoo a = ChoiceFoo.Create(PlutusBoundedBytes.Create(new byte[] { 1 }));
                    ChoiceFOO2 b = ChoiceFOO2.Create(PlutusBoundedBytes.Create(new byte[] { 2 }));
                    return [Convert.ToHexString(ChoiceFoo.Create(ChoiceFoo.Read(a.Raw).Payload).Raw.Span),
                        Convert.ToHexString(ChoiceFOO2.Create(ChoiceFOO2.Read(b.Raw).Payload).Raw.Span)];
                }
            }
            """;
        string[] expected = ["D8799F4101FF", "D87A9F4102FF"];
        Assert.Equal(expected, RunBlueprintProbe("case-ctors.json", blueprint, consumer, "CaseCtors.Blueprint.Probe"));
    }

    [Theory]
    [InlineData("acme/dex-pool", "acme/dex_pool")]
    [InlineData("acme/dex_pool", "acme/dexpool")]
    public void BlueprintNamespacesEqualIgnoringCaseReportBothFiles(string first, string second)
    {
        GeneratorDriverRunResult result = CreateBlueprintDriver("first.json", AcmeDexBlueprint.Replace("acme/dex", first, StringComparison.Ordinal))
            .AddAdditionalTexts([new BlueprintText("second.json", AcmeDexBlueprint.Replace("acme/dex", second, StringComparison.Ordinal))])
            .RunGenerators(CreateCompilation("BlueprintNamespaces", ""), cancellationToken: CancellationToken.None)
            .GetRunResult();
        Diagnostic clash = Assert.Single(result.Diagnostics);
        Assert.Equal("BLUEPRINT005", clash.Id);
        string message = clash.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("first.json", message, StringComparison.Ordinal);
        Assert.Contains("second.json", message, StringComparison.Ordinal);
        Assert.Empty(Assert.Single(result.Results).GeneratedSources);
    }

    [Fact]
    public void BlueprintWithTextAfterTheRootIsRefused()
    {
        GeneratorDriverRunResult result = CreateBlueprintDriver("trailing.json", AcmeDexBlueprint + " trailing")
            .RunGenerators(CreateCompilation("BlueprintTrailing", ""), cancellationToken: CancellationToken.None)
            .GetRunResult();
        Diagnostic refused = Assert.Single(result.Diagnostics);
        Assert.Equal("BLUEPRINT001", refused.Id);
        Assert.Equal("trailing.json", refused.Location.GetLineSpan().Path);
    }

    [Fact]
    public void BlueprintWithShortUnicodeEscapeInTheTextIsRefused()
    {
        string blueprint = AcmeDexBlueprint.Replace("\"acme/dex\"", "\"acme/dex\", \"description\": \"\\u41  \"", StringComparison.Ordinal);
        GeneratorDriverRunResult result = CreateBlueprintDriver("short-escape.json", blueprint)
            .RunGenerators(CreateCompilation("BlueprintShortEscape", ""), cancellationToken: CancellationToken.None)
            .GetRunResult();
        Diagnostic refused = Assert.Single(result.Diagnostics);
        Assert.Equal("BLUEPRINT001", refused.Id);
        Assert.Equal("short-escape.json", refused.Location.GetLineSpan().Path);
    }

    [Fact]
    public void BlueprintOwnPlutusBoundedBytesDoesNotCaptureBytesFields()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "bytes-names" },
              "definitions": {
                "ByteArray": { "dataType": "bytes" },
                "PlutusBoundedBytes": { "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [] }] },
                "Holder": { "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [{ "title": "payload", "$ref": "#/definitions/ByteArray" }] }] }
              }
            }
            """;
        GeneratorDriverRunResult result = CreateBlueprintDriver("bytes-names.json", blueprint)
            .RunGenerators(CreateCompilation("BlueprintBytesNames", ""), cancellationToken: CancellationToken.None)
            .GetRunResult();
        Assert.Empty(result.Diagnostics);
        string types = Assert.Single(Assert.Single(result.Results).GeneratedSources,
            static generated => generated.HintName.EndsWith(".Types.g.cs", StringComparison.Ordinal)).SourceText.ToString();
        Assert.Contains("public partial record PlutusBoundedBytes()", types, StringComparison.Ordinal);
        Assert.Contains("global::Chrysalis.Codec.Types.Cardano.Core.Common.PlutusBoundedBytes Payload", types, StringComparison.Ordinal);
    }

    [Fact]
    public void BlueprintListOfItselfReportsBlueprint001()
    {
        const string rose = /*lang=json,strict*/ """
            {
              "preamble": { "title": "forest" },
              "definitions": { "Rose": { "dataType": "list", "items": { "$ref": "#/definitions/Rose" } } }
            }
            """;
        GeneratorDriverRunResult result = CreateBlueprintDriver("first.json", AcmeDexBlueprint)
            .AddAdditionalTexts([new BlueprintText("second.json", rose)])
            .RunGenerators(CreateCompilation("BlueprintRose", ""), cancellationToken: CancellationToken.None)
            .GetRunResult();
        Diagnostic refused = Assert.Single(result.Diagnostics);
        Assert.Equal("BLUEPRINT001", refused.Id);
        Assert.Equal("second.json", refused.Location.GetLineSpan().Path);
        Assert.Contains("Rose", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        _ = Assert.Single(Assert.Single(result.Results).GeneratedSources,
            static generated => generated.HintName.EndsWith(".Types.g.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void BlueprintCutShortReportsBlueprint001AndOthersGenerate()
    {
        GeneratorDriverRunResult result = CreateBlueprintDriver("first.json", AcmeDexBlueprint)
            .AddAdditionalTexts([new BlueprintText("second.json", "{\"preamble\"")])
            .RunGenerators(CreateCompilation("BlueprintCutShort", ""), cancellationToken: CancellationToken.None)
            .GetRunResult();
        Diagnostic refused = Assert.Single(result.Diagnostics);
        Assert.Equal("BLUEPRINT001", refused.Id);
        Assert.Equal("second.json", refused.Location.GetLineSpan().Path);
        _ = Assert.Single(Assert.Single(result.Results).GeneratedSources,
            static generated => generated.HintName.EndsWith(".Types.g.cs", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"index\": \"1\", ")]
    [InlineData("\"index\": -1, ")]
    [InlineData("\"index\": 2147483648, ")]
    public void BlueprintConstructorWithoutIndexReportsBlueprint001(string index)
    {
        const string choice = /*lang=json,strict*/ """
            {
              "preamble": { "title": "choice" },
              "definitions": {
                "Choice": { "anyOf": [
                  { "title": "Left", "dataType": "constructor", "index": 0, "fields": [] },
                  { "title": "Right", "dataType": "constructor", "index": 1, "fields": [] }
                ] }
              }
            }
            """;
        GeneratorDriverRunResult result = CreateBlueprintDriver("first.json", AcmeDexBlueprint)
            .AddAdditionalTexts([new BlueprintText("second.json", choice.Replace("\"index\": 0, ", index, StringComparison.Ordinal))])
            .RunGenerators(CreateCompilation("BlueprintChoice", ""), cancellationToken: CancellationToken.None)
            .GetRunResult();
        Diagnostic refused = Assert.Single(result.Diagnostics);
        Assert.Equal("BLUEPRINT001", refused.Id);
        Assert.Equal("second.json", refused.Location.GetLineSpan().Path);
        Assert.Contains("Left", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        _ = Assert.Single(Assert.Single(result.Results).GeneratedSources,
            static generated => generated.HintName.EndsWith(".Types.g.cs", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(/*lang=json,strict*/ """{ "dataType": "bytes" }""", /*lang=json,strict*/ """{ "title": "kind", "$ref": "#/definitions/Typo" }""", "Typo")]
    [InlineData(/*lang=json,strict*/ """{ "dataType": "#data" }""", /*lang=json,strict*/ """{ "title": "kind", "$ref": "#/definitions/Odd" }""", "#data")]
    [InlineData(/*lang=json,strict*/ """{ "dataType": "float" }""", /*lang=json,strict*/ """{ "title": "kind", "$ref": "#/definitions/Odd" }""", "float")]
    [InlineData(/*lang=json,strict*/ """{ "dataType": "bytes" }""", /*lang=json,strict*/ """{ "title": "kind", "dataType": "#data" }""", "#data")]
    [InlineData(/*lang=json,strict*/ """{ "anyOf": [{ "dataType": "bytes" }, { "$ref": "#/definitions/Typo" }] }""", /*lang=json,strict*/ """{ "title": "kind", "$ref": "#/definitions/Odd" }""", "Typo")]
    public void BlueprintUntypableSchemaReportsBlueprint001(string odd, string field, string named)
    {
        const string untypable = /*lang=json,strict*/ """
            {
              "preamble": { "title": "untypable" },
              "definitions": {
                "Odd": "ODD",
                "Holder": { "anyOf": [{ "dataType": "constructor", "index": 0, "fields": ["FIELD"] }] }
              }
            }
            """;
        string text = untypable.Replace("\"ODD\"", odd, StringComparison.Ordinal).Replace("\"FIELD\"", field, StringComparison.Ordinal);
        GeneratorDriverRunResult result = CreateBlueprintDriver("first.json", AcmeDexBlueprint)
            .AddAdditionalTexts([new BlueprintText("second.json", text)])
            .RunGenerators(CreateCompilation("BlueprintUntypable", ""), cancellationToken: CancellationToken.None)
            .GetRunResult();
        Diagnostic refused = Assert.Single(result.Diagnostics);
        Assert.Equal("BLUEPRINT001", refused.Id);
        Assert.Equal("second.json", refused.Location.GetLineSpan().Path);
        Assert.Contains(named, refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // CIP-57's builtin types ("#integer", "#string", …) are the machine's own and no Plutus data: a definition of one and a field of one are both opaque.
    [Fact]
    public void BlueprintBuiltinTypeIsPlutusData()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "builtin-types" },
              "definitions": {
                "Text": { "dataType": "#string" },
                "Holder": { "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [{ "title": "named", "$ref": "#/definitions/Text" }, { "title": "inline", "dataType": "#pair" }] }] }
              }
            }
            """;
        Assembly assembly = EmitBlueprintAssembly("BlueprintBuiltin", blueprint, out GeneratorDriverRunResult result);
        Assert.Empty(result.Diagnostics);
        Type holder = Assert.Single(assembly.GetTypes(), static type => type.Name == "Holder");
        Assert.Equal(["PlutusData", "PlutusData"], [holder.GetProperty("Named")!.PropertyType.Name, holder.GetProperty("Inline")!.PropertyType.Name]);
    }

    // A script that takes a "#integer" parameter wants the machine's own integer (CIP-57, "Core vocabulary"), and the generated constructor applies Plutus data: no validator is generated rather than one with a wrong hash. The type may be named directly, by a $ref, or by an arm of the anyOf that a $ref names, after an arm that names the same definition again, which is read once.
    [Theory]
    [InlineData(/*lang=json,strict*/ """{ "dataType": "#integer" }""")]
    [InlineData(/*lang=json,strict*/ """{ "$ref": "#/definitions/Count" }""")]
    [InlineData(/*lang=json,strict*/ """{ "$ref": "#/definitions/Either" }""")]
    public void BlueprintBuiltinParameterReportsBlueprint001(string schema)
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "builtin-parameter", "plutusVersion": "v3" },
              "validators": [
                {
                  "title": "vault.vault.spend",
                  "parameters": [{ "title": "count", "schema": "SCHEMA" }],
                  "compiledCode": "4701000022220011",
                  "hash": "f630ed7a34084de8bd767d21f345c42e35b5a25165e5aba335c33766"
                }
              ],
              "definitions": { "Count": { "dataType": "#integer" }, "Either": { "anyOf": [{ "$ref": "#/definitions/Either" }, { "$ref": "#/definitions/Count" }, { "dataType": "#bytes" }] } }
            }
            """;
        // The generator writes that constructor only where it finds this type of Chrysalis.Tx.
        const string tx = "namespace Chrysalis.Tx.Extensions; public static class ScriptExtensions { }";
        GeneratorDriverRunResult result = CreateBlueprintDriver("builtin-parameter.json", blueprint.Replace("\"SCHEMA\"", schema, StringComparison.Ordinal))
            .RunGenerators(CreateCompilation("BlueprintBuiltinParameter", tx), cancellationToken: CancellationToken.None)
            .GetRunResult();
        Diagnostic refused = Assert.Single(result.Diagnostics);
        Assert.Equal("BLUEPRINT001", refused.Id);
        Assert.Contains("Validator 'vault.vault.spend' takes a parameter of dataType '#integer'", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain(Assert.Single(result.Results).GeneratedSources,
            static generated => generated.HintName.EndsWith(".Validators.g.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void BlueprintWithoutPlutusVersionWarnsAndHasNoScript()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "unversioned" },
              "validators": [
                {
                  "title": "lock.lock.spend",
                  "compiledCode": "4701000022220011",
                  "hash": "11111111111111111111111111111111111111111111111111111111"
                }
              ]
            }
            """;
        GeneratorDriver driver = CreateBlueprintDriver("unversioned.json", blueprint).RunGeneratorsAndUpdateCompilation(
            CreateCompilation("BlueprintWithoutVersion", ""), out Compilation output, out _, cancellationToken: CancellationToken.None);
        Diagnostic warning = Assert.Single(driver.GetRunResult().Diagnostics);
        Assert.Equal("BLUEPRINT004", warning.Id);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal("unversioned.json", warning.Location.GetLineSpan().Path);
        Assert.Contains("unversioned", warning.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        INamedTypeSymbol? validator = output.GetTypeByMetadataName("Unversioned.Blueprint.LockLockSpend");
        Assert.NotNull(validator);
        Assert.Equal(["CompiledCode", "Hash", "PlutusVersion", "MainnetAddress", "TestnetAddress"], [.. validator.GetMembers()
            .Where(static member => member.DeclaredAccessibility == Accessibility.Public && member.Kind != SymbolKind.Method)
            .Select(static member => member.Name)]);
        using MemoryStream image = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = output.Emit(image, cancellationToken: CancellationToken.None);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
    }

    [Fact]
    public void BlueprintMapWithBytesValueKeepsEveryPair()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "map-bytes" },
              "definitions": {
                "ByteArray": { "dataType": "bytes" },
                "Int": { "dataType": "integer" },
                "Dict$Int_ByteArray": { "title": "Dict", "dataType": "map", "keys": { "$ref": "#/definitions/Int" }, "values": { "$ref": "#/definitions/ByteArray" } },
                "Option$Dict$Int_ByteArray": { "title": "Option", "anyOf": [
                  { "title": "Some", "dataType": "constructor", "index": 0, "fields": [{ "$ref": "#/definitions/Dict$Int_ByteArray" }] },
                  { "title": "None", "dataType": "constructor", "index": 1, "fields": [] }
                ] },
                "Holder": { "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [
                  { "title": "pairs", "$ref": "#/definitions/Dict$Int_ByteArray" },
                  { "title": "maybe", "$ref": "#/definitions/Option$Dict$Int_ByteArray" }
                ] }] }
              }
            }
            """;
        // Hand-made expected bytes, not Aiken output: the map A2 01 41AA 01 41BB holds the key 1 twice, alone and inside Some (D8799F..FF).
        const string consumer = """
            global using System;
            using Chrysalis.Codec.Serialization;
            using Chrysalis.Codec.Types;
            using Chrysalis.Codec.Types.Cardano.Core.Common;

            namespace MapBytes.Blueprint;
            public static class Probe
            {
                public static string[] RoundTrip()
                {
                    Holder read = Holder.Read(Convert.FromHexString("D8799FA20141AA0141BBD8799FA20141AA0141BBFFFF"));
                    PlutusMap<PlutusBigInt, PlutusBoundedBytes> map = PlutusMap<PlutusBigInt, PlutusBoundedBytes>.Create([
                        new(PlutusInt.Create(1), PlutusBoundedBytes.Create(new byte[] { 0xAA })),
                        new(PlutusInt.Create(1), PlutusBoundedBytes.Create(new byte[] { 0xBB }))]);
                    Holder fresh = Holder.Create(map, Some<PlutusMap<PlutusBigInt, PlutusBoundedBytes>>.Create(map));
                    return [Convert.ToHexString(CborSerializer.Serialize(read.Pairs.Value[0].Key)) + Convert.ToHexString(read.Pairs.Value[0].Value.Value.Span),
                        Convert.ToHexString(CborSerializer.Serialize(read.Pairs.Value[1].Key)) + Convert.ToHexString(read.Pairs.Value[1].Value.Value.Span),
                        Convert.ToHexString(CborSerializer.Serialize(fresh))];
                }
            }
            """;
        string[] expected = ["01AA", "01BB", "D8799FA20141AA0141BBD8799FA20141AA0141BBFFFF"];
        Assert.Equal(expected, RunBlueprintProbe("map-bytes.json", blueprint, consumer, "MapBytes.Blueprint.Probe"));
    }

    [Fact]
    public void BlueprintBareConstructorDefinitionIsTyped()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "bare-ctor" },
              "definitions": {
                "ByteArray": { "dataType": "bytes" },
                "a/Leaf": { "title": "Leaf", "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [] }] },
                "b/Leaf": { "title": "Leaf", "anyOf": [{ "dataType": "constructor", "index": 1, "fields": [] }] },
                "Holder": { "title": "Holder", "dataType": "constructor", "index": 0, "fields": [
                  { "title": "payload", "$ref": "#/definitions/ByteArray" },
                  { "title": "leaf", "$ref": "#/definitions/a~1Leaf" }
                ] }
              }
            }
            """;
        const string consumer = """
            global using System;
            using Chrysalis.Codec.Types.Cardano.Core.Common;

            namespace BareCtor.Blueprint;
            public static class Probe
            {
                public static string[] RoundTrip()
                {
                    Holder built = Holder.Create(PlutusBoundedBytes.Create(new byte[] { 0xAA }), ALeaf.Create());
                    ALeaf leaf = Holder.Read(built.Raw).Leaf;
                    return [Convert.ToHexString(built.Raw.Span), Convert.ToHexString(leaf.Raw.Span)];
                }
            }
            """;
        string[] expected = ["D8799F41AAD87980FF", "D87980"];
        Assert.Equal(expected, RunBlueprintProbe("bare-ctor.json", blueprint, consumer, "BareCtor.Blueprint.Probe"));
    }

    [Fact]
    public void BlueprintOneOfIsReadAsAnyOf()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "one-of" },
              "definitions": {
                "Move": { "title": "Move", "oneOf": [
                  { "title": "Pause", "dataType": "constructor", "index": 0, "fields": [] },
                  { "title": "Resume", "dataType": "constructor", "index": 1, "fields": [] }
                ] }
              }
            }
            """;
        const string consumer = """
            global using System;

            namespace OneOf.Blueprint;
            public static class Probe
            {
                public static string[] RoundTrip()
                {
                    IMove pause = Pause.Create();
                    IMove resume = Resume.Create();
                    return [Convert.ToHexString(pause.Raw.Span), Convert.ToHexString(resume.Raw.Span)];
                }
            }
            """;
        string[] expected = ["D87980", "D87A80"];
        Assert.Equal(expected, RunBlueprintProbe("one-of.json", blueprint, consumer, "OneOf.Blueprint.Probe"));
    }

    [Theory]
    [InlineData("compiledCode", "v3")]
    [InlineData("hash", "v3")]
    [InlineData("hash", "v9")]
    public void BlueprintValidatorWithoutCompiledCodeOrHashReportsBlueprint001(string missing, string version)
    {
        string kept = missing == "hash" ? "\"compiledCode\": \"4701000022220011\"" : "\"hash\": \"22222222222222222222222222222222222222222222222222222222\"";
        string blueprint = $$"""
            {
              "preamble": { "title": "nocode", "plutusVersion": "{{version}}" },
              "validators": [{ "title": "lock.lock.spend", {{kept}} }],
              "definitions": { "ByteArray": { "dataType": "bytes" } }
            }
            """;
        GeneratorDriverRunResult result = CreateBlueprintDriver("nocode.json", blueprint)
            .RunGenerators(CreateCompilation("BlueprintWithoutCode", ""), cancellationToken: CancellationToken.None)
            .GetRunResult();
        Diagnostic refused = Assert.Single(result.Diagnostics);
        Assert.Equal("BLUEPRINT001", refused.Id);
        Assert.Contains("lock.lock.spend", refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain(Assert.Single(result.Results).GeneratedSources,
            static generated => generated.HintName.EndsWith(".Validators.g.cs", StringComparison.Ordinal));
        _ = Assert.Single(Assert.Single(result.Results).GeneratedSources,
            static generated => generated.HintName.EndsWith(".Types.g.cs", StringComparison.Ordinal));
    }

    // V1 is the always-succeeds script of cardano-cli's examples, whose hash is published; V2 and V3 are validators of aiken-079.json and cbor-vectors.json with the hash Aiken wrote.
    [Theory]
    [InlineData("v1", "4d01000033222220051200120011", "67f33146617a5e61936081db3b2117cbf59bd2123748f58ac9678656")]
    [InlineData("v2", "5853010000323232322253330033370e900018021baa00113253330043370e002902a0a4c26cac6eb40084c8c894ccc018cdc399b800030024815052613656375a600e600c6ea8008dd68012b9a5573aaae795d081", "1cb810eff560f2aa83e3bf8bc1c8bb44b5d90b3c3fa9bb5b3008ec63")]
    [InlineData("v3", "586a01010029800aba2aba1aab9eaab9dab9a4888896600264653001300600198031803800cc0180092225980099b8748008c01cdd500144c8c96600266e1d2000300937546016601800514a314a28040c028004c020dd50014590060c018004c00cdd5003452689b2b20021", "8cd3c788bfb0226d2efa0c5775a91fd697364628cbd449315430f779")]
    public void BlueprintValidatorWithTheHashOfItsCodeIsGenerated(string version, string compiledCode, string hash)
    {
        string blueprint = $$"""
            {
              "preamble": { "title": "hashed", "plutusVersion": "{{version}}" },
              "validators": [{ "title": "lock.lock.spend", "compiledCode": "{{compiledCode}}", "hash": "{{hash}}" }]
            }
            """;
        GeneratorDriverRunResult result = CreateBlueprintDriver("hashed.json", blueprint)
            .RunGenerators(CreateCompilation("BlueprintHashed", ""), cancellationToken: CancellationToken.None)
            .GetRunResult();
        Assert.Empty(result.Diagnostics);
        GeneratedSourceResult validators = Assert.Single(Assert.Single(result.Results).GeneratedSources,
            static generated => generated.HintName.EndsWith(".Validators.g.cs", StringComparison.Ordinal));
        Assert.Contains($"public const string Hash = \"{hash}\";", validators.SourceText.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void BlueprintValidatorWhoseHashIsNotItsCodesReportsBlueprint001()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "wrong-hash", "plutusVersion": "v3" },
              "validators": [{ "title": "lock.lock.spend", "compiledCode": "4701000022220011", "hash": "11111111111111111111111111111111111111111111111111111111" }]
            }
            """;
        GeneratorDriverRunResult result = CreateBlueprintDriver("wrong-hash.json", blueprint)
            .RunGenerators(CreateCompilation("BlueprintWrongHash", ""), cancellationToken: CancellationToken.None)
            .GetRunResult();
        Diagnostic refused = Assert.Single(result.Diagnostics);
        Assert.Equal("BLUEPRINT001", refused.Id);
        Assert.Equal("wrong-hash.json", refused.Location.GetLineSpan().Path);
        Assert.Equal(
            "Failed to generate types from blueprint: Validator 'lock.lock.spend' gives the hash 11111111111111111111111111111111111111111111111111111111, but its compiledCode hashes to f630ed7a34084de8bd767d21f345c42e35b5a25165e5aba335c33766, so an address built from the given hash could never be spent; correct the hash or the code, or remove the validator from the blueprint; this blueprint's validators are not generated.",
            refused.GetMessage(CultureInfo.InvariantCulture));
        Assert.DoesNotContain(Assert.Single(result.Results).GeneratedSources,
            static generated => generated.HintName.EndsWith(".Validators.g.cs", StringComparison.Ordinal));
    }

    // The always-succeeds v1 script, with the hash of its code wrapped once: wrapped twice, as cardano-cli's text envelope holds it, bare, and cut short.
    // The v3 one with a byte after its byte string is refused under v3 only: under v1 it passes and meets the hash check.
    [Theory]
    [InlineData("v1", "4e4d01000033222220051200120011", "has a compiledCode that is wrapped twice,")]
    [InlineData("v1", "01000033222220051200120011", "has a compiledCode that is not wrapped,")]
    [InlineData("v1", "47010000", "has a compiledCode that is cut short,")]
    [InlineData("v3", "470100002222001100", "has a compiledCode with bytes after its byte string,")]
    [InlineData("v1", "470100002222001100", "but its compiledCode hashes to")]
    public void BlueprintValidatorWhoseCodeIsNotWrappedOnceReportsBlueprint001(string version, string compiledCode, string refusal)
    {
        string blueprint = $$"""
            {
              "preamble": { "title": "wrapping", "plutusVersion": "{{version}}" },
              "validators": [{ "title": "lock.lock.spend", "compiledCode": "{{compiledCode}}", "hash": "67f33146617a5e61936081db3b2117cbf59bd2123748f58ac9678656" }]
            }
            """;
        GeneratorDriverRunResult result = CreateBlueprintDriver("wrapping.json", blueprint)
            .RunGenerators(CreateCompilation("BlueprintWrapping", ""), cancellationToken: CancellationToken.None)
            .GetRunResult();
        Diagnostic refused = Assert.Single(result.Diagnostics);
        Assert.Equal("BLUEPRINT001", refused.Id);
        Assert.Contains(refusal, refused.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // Titles that meet the members of a generated record, or once suffixed another field, a field named like the type of another field, a prefixed case named like a type, and a validator named like a type.
    [Fact]
    public void BlueprintNamesThatMeetGeneratedMembersOrOtherTypesAreRenamed()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "members", "plutusVersion": "v3" },
              "validators": [{ "title": "Address", "compiledCode": "4701000022220011", "hash": "f630ed7a34084de8bd767d21f345c42e35b5a25165e5aba335c33766" }],
              "definitions": {
                "Int": { "dataType": "integer" },
                "Address": { "title": "Address", "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [{ "title": "raw", "$ref": "#/definitions/Int" }, { "title": "raw_value", "$ref": "#/definitions/Int" }] }] },
                "Write": { "title": "Write", "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [
                  { "title": "address", "$ref": "#/definitions/Int" },
                  { "title": "treasury", "$ref": "#/definitions/Address" },
                  { "title": "is_indefinite", "$ref": "#/definitions/Int" },
                  { "title": "clone", "$ref": "#/definitions/Int" },
                  { "title": "create", "$ref": "#/definitions/Int" }
                ] }] },
                "Action": { "title": "Action", "anyOf": [
                  { "title": "Create", "dataType": "constructor", "index": 0, "fields": [] },
                  { "title": "Mint", "dataType": "constructor", "index": 1, "fields": [{ "title": "read", "$ref": "#/definitions/Int" }, { "title": "READ", "$ref": "#/definitions/Int" }] }
                ] },
                "Pool": { "title": "Pool", "anyOf": [
                  { "title": "Mint", "dataType": "constructor", "index": 0, "fields": [] },
                  { "title": "Close", "dataType": "constructor", "index": 1, "fields": [] }
                ] },
                "ActionMint": { "title": "ActionMint", "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [] }] }
              }
            }
            """;
        const string consumer = """
            global using System;
            using Chrysalis.Codec.Types.Cardano.Core.Common;

            namespace Members.Blueprint;
            public static class Probe
            {
                public static string[] RoundTrip()
                {
                    PlutusInt one = PlutusInt.Create(1);
                    WriteValue write = WriteValue.Read(WriteValue.Create(one, Address.Create(one, one), one, one, one).Raw);
                    ActionMint2 mint = ActionMint2.Create(one, one);
                    _ = new object[] { write.Address, write.Treasury.RawValueValue, write.Treasury.RawValue, write.IsIndefiniteValue, write.CloneValue, write.CreateValue, mint.ReadValue, mint.READ };
                    return [Convert.ToHexString(write.Raw.Span), Convert.ToHexString(mint.Raw.Span), Convert.ToHexString(ActionCreate.Create().Raw.Span), Address2.Hash];
                }
            }
            """;

        string[] expected = ["D8799F01D8799F0101FF010101FF", "D87A9F0101FF", "D87980", "f630ed7a34084de8bd767d21f345c42e35b5a25165e5aba335c33766"];
        Assert.Equal(expected, RunBlueprintProbe("members.json", blueprint, consumer, "Members.Blueprint.Probe"));
    }

    // CIP-57 lets an anyOf arm be any schema, but an arm with an index and no dataType is still a constructor; a $ref is a URI fragment, which may be percent-encoded (RFC 6901, section 6), and a key that itself holds an escape is taken as written.
    [Fact]
    public void BlueprintArmThatIsNotAConstructorAndPercentEncodedRefAreRead()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "forms" },
              "definitions": {
                "Int<Big>": { "dataType": "integer" },
                "Int%3CSmall%3E": { "dataType": "integer" },
                "Id": { "title": "Id", "anyOf": [{ "dataType": "bytes" }, { "$ref": "#/definitions/Int%3CBig%3E" }] },
                "Action": { "title": "Action", "anyOf": [{ "title": "Mint", "index": 0, "fields": [] }, { "title": "Burn", "index": 1, "fields": [] }] },
                "Holder": { "title": "Holder", "anyOf": [{ "dataType": "constructor", "index": 0, "fields": [
                  { "title": "id", "$ref": "#/definitions/Id" },
                  { "title": "amount", "$ref": "#/definitions/Int%3CBig%3E" },
                  { "title": "small", "$ref": "#/definitions/Int%3CSmall%3E" },
                  { "title": "action", "$ref": "#/definitions/Action" }
                ] }] }
              }
            }
            """;
        const string consumer = """
            global using System;
            using Chrysalis.Codec.Types.Cardano.Core.Common;

            namespace Forms.Blueprint;
            public static class Probe
            {
                public static string[] RoundTrip() => [Convert.ToHexString(Holder.Create(PlutusUint64.Create(7), PlutusInt.Create(5), PlutusInt.Create(6), Burn.Create()).Raw.Span)];
            }
            """;

        Assert.Equal(["D8799F070506D87A80FF"], RunBlueprintProbe("forms.json", blueprint, consumer, "Forms.Blueprint.Probe"));
    }

    private static string[] RunBlueprintProbe(string file, string blueprint, string consumer, string probeType)
    {
        GeneratorDriver driver = CreateBlueprintDriver(file, blueprint).RunGeneratorsAndUpdateCompilation(
            CreateCompilation("BlueprintProbe", consumer), out Compilation output, out _, cancellationToken: CancellationToken.None);
        Assert.Empty(driver.GetRunResult().Diagnostics);
        using MemoryStream image = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = output.Emit(image, cancellationToken: CancellationToken.None);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        Type probe = Assembly.Load(image.ToArray()).GetType(probeType, throwOnError: true)!;
        return Assert.IsType<string[]>(probe.GetMethod("RoundTrip")!.Invoke(null, null));
    }

    private static Task VerifyBlueprint(string file, string digest)
    {
        string path = Path.Combine(FreshReencodeTests.RepositoryRoot(), "src", "Chrysalis.Codec.Blueprint.Test", "data", file);
        byte[] source = FreshReencodeTests.Verified(path, digest);
        GeneratorDriverRunResult result = CreateBlueprintDriver(file, Encoding.UTF8.GetString(source))
            .RunGenerators(CreateCompilation("BlueprintSnapshots", ""), cancellationToken: CancellationToken.None)
            .GetRunResult();
        Assert.Empty(result.Diagnostics);
        GeneratedSourceResult declarations = Assert.Single(Assert.Single(result.Results).GeneratedSources,
            static generated => generated.HintName.EndsWith(".Types.g.cs", StringComparison.Ordinal));
        VerifySettings settings = new();
        settings.UseDirectory("Snapshots");
        settings.DisableDiff();
        return Verifier.Verify(declarations.SourceText.ToString(), "cs", settings);
    }

    private static CSharpGeneratorDriver CreateBlueprintDriver(string path, string text) => CSharpGeneratorDriver.Create(
        [new BlueprintSourceGenerator().AsSourceGenerator()],
        additionalTexts: [new BlueprintText(path, text)],
        parseOptions: ParseOptions);

    private sealed class BlueprintText(string path, string text) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text, Encoding.UTF8);
    }
}
