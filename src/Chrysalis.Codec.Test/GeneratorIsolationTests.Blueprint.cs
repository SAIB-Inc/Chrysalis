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
                  "hash": "11111111111111111111111111111111111111111111111111111111"
                },
                {
                  "title": "open.open.spend",
                  "compiledCode": "4701000022220011",
                  "hash": "22222222222222222222222222222222222222222222222222222222"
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
        Assert.Contains("vault.vault.spend", warning.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        INamedTypeSymbol? vault = output.GetTypeByMetadataName("Params.Blueprint.VaultVaultSpend");
        Assert.NotNull(vault);
        Assert.Equal(["CompiledCode", "PlutusVersion"], [.. vault.GetMembers().Select(static member => member.Name)]);
        using MemoryStream image = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = output.Emit(image, cancellationToken: CancellationToken.None);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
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
