namespace Chrysalis.Codec.CodeGen.Blueprint.Models;

internal sealed class BlueprintFile
{
    public BlueprintPreamble? Preamble { get; set; }

    public List<BlueprintValidator> Validators { get; set; } = [];

    public Dictionary<string, SchemaNode> Definitions { get; set; } = [];
}

internal sealed class BlueprintPreamble
{
    public string Title { get; set; } = "";

    public string PlutusVersion { get; set; } = "";
}

internal sealed class BlueprintValidator
{
    public string Title { get; set; } = "";

    public List<SchemaNode>? Parameters { get; set; }

    public string CompiledCode { get; set; } = "";

    public string Hash { get; set; } = "";
}
