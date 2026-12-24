using System.Reflection;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.Test;

public partial class GeneratorIsolationTests
{
    // What a blueprint says is text in the generated class, never code: a title is one XML-escaped comment line, a version is a literal equal to it, and a code that is not hex is left out.
    [Fact]
    public void BlueprintTitleVersionAndCodeStayText()
    {
        const string version = "v3\"; public class InjectedVersion { } //";
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "free-text", "plutusVersion": "v3\"; public class InjectedVersion { } //" },
              "validators": [
                {
                  "title": "lock.spend\npublic class Injected { }\n// */ <b> & c",
                  "compiledCode": "00\"; public class InjectedCode { } //",
                  "hash": "11111111111111111111111111111111111111111111111111111111"
                }
              ]
            }
            """;
        Assembly assembly = EmitBlueprintAssembly("BlueprintFreeText", blueprint, out GeneratorDriverRunResult result);
        Assert.Equal(["BLUEPRINT004", "BLUEPRINT006"], [.. result.Diagnostics.Select(static diagnostic => diagnostic.Id)]);
        GeneratedSourceResult validators = Assert.Single(Assert.Single(result.Results).GeneratedSources,
            static generated => generated.HintName.EndsWith(".Validators.g.cs", StringComparison.Ordinal));
        string comment = Assert.Single(validators.SourceText.Lines, static line => line.ToString().Contains("public class Injected { }", StringComparison.Ordinal)).ToString();
        Assert.Equal("/// Validator: lock.spend public class Injected { } // */ &lt;b&gt; &amp; c", comment);
        Type[] types = assembly.GetTypes();
        Assert.DoesNotContain(types, static type => type.Name is "Injected" or "InjectedCode" or "InjectedVersion");
        Type validator = Assert.Single(types, static type => type.GetField("PlutusVersion") is not null);
        Assert.Equal(version, (string?)validator.GetField("PlutusVersion")!.GetRawConstantValue());
        Assert.Null(validator.GetField("CompiledCode"));
        Assert.Equal("11111111111111111111111111111111111111111111111111111111", (string?)validator.GetField("Hash")!.GetRawConstantValue());
    }

    // A hash is what the addresses are built from: one that is not hex leaves out the Hash constant and the addresses.
    [Fact]
    public void BlueprintHashThatIsNotHexIsLeftOutWithTheAddresses()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "bad-hash", "plutusVersion": "none" },
              "validators": [{ "title": "lock.spend", "compiledCode": "4701000022220011", "hash": "zz\"; public class InjectedHash { } //" }]
            }
            """;
        Assembly assembly = EmitBlueprintAssembly("BlueprintBadHash", blueprint, out GeneratorDriverRunResult result);
        Assert.Equal(["BLUEPRINT004", "BLUEPRINT006"], [.. result.Diagnostics.Select(static diagnostic => diagnostic.Id)]);
        Type validator = assembly.GetType("BadHash.Blueprint.LockSpend", throwOnError: true)!;
        Assert.DoesNotContain(assembly.GetTypes(), static type => type.Name == "InjectedHash");
        Assert.Equal("4701000022220011", (string?)validator.GetField("CompiledCode")!.GetRawConstantValue());
        Assert.Null(validator.GetField("Hash"));
        Assert.Null(validator.GetProperty("MainnetAddress"));
        Assert.Null(validator.GetProperty("TestnetAddress"));
        Assert.Null(validator.GetMethod("GetAddress"));
    }

    // A parameter's title goes into the remarks line as the validator's title goes into its summary.
    [Fact]
    public void BlueprintParameterTitleStaysOneCommentLine()
    {
        const string blueprint = /*lang=json,strict*/ """
            {
              "preamble": { "title": "param-text", "plutusVersion": "v3" },
              "validators": [
                {
                  "title": "vault.vault.spend",
                  "parameters": [{ "title": "owner\npublic class InjectedParameter { }\n// <i>", "schema": { "$ref": "#/definitions/ByteArray" } }],
                  "compiledCode": "4701000022220011",
                  "hash": "f630ed7a34084de8bd767d21f345c42e35b5a25165e5aba335c33766"
                }
              ],
              "definitions": { "ByteArray": { "dataType": "bytes" } }
            }
            """;
        Assembly assembly = EmitBlueprintAssembly("BlueprintParameterText", blueprint, out GeneratorDriverRunResult result);
        Assert.Equal("BLUEPRINT003", Assert.Single(result.Diagnostics).Id);
        GeneratedSourceResult validators = Assert.Single(Assert.Single(result.Results).GeneratedSources,
            static generated => generated.HintName.EndsWith(".Validators.g.cs", StringComparison.Ordinal));
        string remarks = Assert.Single(validators.SourceText.Lines, static line => line.ToString().Contains("<remarks>", StringComparison.Ordinal)).ToString();
        Assert.Equal(
            "/// <remarks>Takes parameters (owner public class InjectedParameter { } // &lt;i&gt;), which must be applied before it has a script or an address; reference Chrysalis.Tx (or the Chrysalis package) to generate a constructor that takes them.</remarks>",
            remarks);
        Assert.DoesNotContain(assembly.GetTypes(), static type => type.Name == "InjectedParameter");
    }

    private static Assembly EmitBlueprintAssembly(string name, string blueprint, out GeneratorDriverRunResult result)
    {
        GeneratorDriver driver = CreateBlueprintDriver(name + ".json", blueprint).RunGeneratorsAndUpdateCompilation(
            CreateCompilation(name, ""), out Compilation output, out _, cancellationToken: CancellationToken.None);
        result = driver.GetRunResult();
        using MemoryStream image = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = output.Emit(image, cancellationToken: CancellationToken.None);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return Assembly.Load(image.ToArray());
    }
}
