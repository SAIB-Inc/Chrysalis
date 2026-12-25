using Chrysalis.Codec.CodeGen.Blueprint.Models;

namespace Chrysalis.Codec.CodeGen.Blueprint.Analysis;

/// <summary>
/// Classifies what kind of C# type each schema node should map to.
/// </summary>
internal enum TypeCategory
{
    PrimitiveBytes,

    PrimitiveInteger,

    PrimitiveBool,

    PrimitiveData,

    SingleConstructor,

    Union,

    Option,

    Tuple,

    List,

    Map,

    Ref
}

/// <summary>
/// A fully resolved type ready for code generation.
/// </summary>
internal sealed class ResolvedType
{
    public string DefinitionKey { get; set; } = "";

    public string TypeName { get; set; } = "";

    public TypeCategory Category { get; set; }

    public List<ResolvedConstructor>? Constructors { get; set; }

    public List<ResolvedField>? TupleFields { get; set; }

    public ResolvedType? ListElementType { get; set; }

    public ResolvedType? OptionInnerType { get; set; }

    public ResolvedType? MapKeyType { get; set; }

    public ResolvedType? MapValueType { get; set; }

    public ResolvedType? Target { get; set; }
}

/// <summary>
/// A resolved constructor variant.
/// </summary>
internal sealed class ResolvedConstructor
{
    public string Name { get; set; } = "";

    public int Index { get; set; }

    public List<ResolvedField> Fields { get; set; } = [];
}

/// <summary>
/// A resolved field within a constructor or tuple.
/// </summary>
internal sealed class ResolvedField
{
    public string Name { get; set; } = "";

    public int Order { get; set; }

    public ResolvedType Type { get; set; } = new();

    public string CSharpType => SchemaResolver.GetCSharpTypeName(Type);
}

/// <summary>
/// Resolves $ref pointers and builds a flat list of types to generate.
/// </summary>
internal sealed class SchemaResolver
{
    // Qualify SDK leaves at their origin; a bare name may refer to a blueprint-local record.
    internal const string SdkPlutusData = "global::Chrysalis.Codec.Types.Cardano.Core.Common.PlutusData";
    private const string SdkPlutusBigInt = "global::Chrysalis.Codec.Types.Cardano.Core.Common.PlutusBigInt";
    private const string SdkPlutusBytes = "global::Chrysalis.Codec.Types.Cardano.Core.Common.PlutusBoundedBytes";

    private readonly Dictionary<string, SchemaNode> _definitions;
    private readonly Dictionary<string, ResolvedType> _resolved = [];
    private readonly Dictionary<string, ResolvedType> _inProgress = [];
    private readonly TypeClassifier _classifier;

    /// <summary>
    /// Initializes a new instance of the <see cref="SchemaResolver"/> class.
    /// </summary>
    /// <param name="definitions">Blueprint definitions to resolve.</param>
    public SchemaResolver(Dictionary<string, SchemaNode> definitions)
    {
        _definitions = definitions;
        _classifier = new TypeClassifier(this);
    }

    /// <summary>
    /// Resolves all definitions and returns the type map.
    /// </summary>
    public Dictionary<string, ResolvedType> ResolveAll()
    {
        foreach (KeyValuePair<string, SchemaNode> kv in _definitions)
        {
            _ = ResolveDefinition(kv.Key);
        }

        HashSet<ResolvedType> path = [];
        foreach (ResolvedType type in _resolved.Values)
        {
            RejectCycle(type, path);
        }

        return _resolved;
    }

    private static void RejectCycle(ResolvedType? type, HashSet<ResolvedType> path)
    {
        type = type?.Target ?? type;
        if (type is { Category: TypeCategory.Option or TypeCategory.List or TypeCategory.Map })
        {
            if (!path.Add(type))
            {
                throw new InvalidOperationException($"Definition '{type.DefinitionKey}' is a list, an option or a map of itself, which has no C# type; put a constructor (a schema with fields) between it and itself.");
            }

            RejectCycle(type.OptionInnerType, path);
            RejectCycle(type.ListElementType, path);
            RejectCycle(type.MapKeyType, path);
            RejectCycle(type.MapValueType, path);
            _ = path.Remove(type);
        }
    }

    /// <summary>
    /// Resolves a single definition by key, with cycle detection.
    /// </summary>
    public ResolvedType? ResolveDefinition(string defKey)
    {
        if (_resolved.TryGetValue(defKey, out ResolvedType? existing))
        {
            return existing;
        }

        if (!_definitions.TryGetValue(defKey, out SchemaNode? schema))
        {
            return null;
        }

        if (_inProgress.TryGetValue(defKey, out ResolvedType? inProgress))
        {
            return inProgress;
        }

        ResolvedType stub = new() { DefinitionKey = defKey, Category = TypeCategory.Ref };
        _inProgress[defKey] = stub;
        ResolvedType resolved = _classifier.Classify(defKey, schema);
        stub.Target = resolved;
        _resolved[defKey] = resolved;
        _ = _inProgress.Remove(defKey);

        return resolved;
    }

    /// <summary>
    /// Decodes a $ref JSON Pointer, a URI fragment, into a definition key (RFC 6901, section 6: percent-decoded first); a key that itself holds a percent escape is taken as written.
    /// </summary>
    public string? ResolveRef(string? refPath)
    {
        const string prefix = "#/definitions/";
        if (refPath == null || !refPath.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        string defKey = refPath.Substring(prefix.Length);
        defKey = defKey.Replace("~1", "/").Replace("~0", "~");
        return _definitions.ContainsKey(defKey) ? defKey : Uri.UnescapeDataString(refPath.Substring(prefix.Length)).Replace("~1", "/").Replace("~0", "~");
    }

    /// <summary>
    /// Returns the type a $ref path names.
    /// </summary>
    public ResolvedType GetTypeForRef(string? refPath) =>
        ResolveRef(refPath) is { } defKey && ResolveDefinition(defKey) is { } resolved
            ? resolved
            : throw new InvalidOperationException($"$ref '{refPath}' names no definition under #/definitions/; add that definition or correct the reference.");

    /// <summary>
    /// Maps a resolved type to its C# type name string.
    /// </summary>
    public static string GetCSharpTypeName(ResolvedType type)
    {
        switch (type.Category)
        {
            case TypeCategory.PrimitiveBytes:
                return SdkPlutusBytes;
            case TypeCategory.PrimitiveInteger:
                return SdkPlutusBigInt;
            case TypeCategory.PrimitiveBool:
                return "global::Chrysalis.Codec.Types.Cardano.Core.Common.PlutusBool";
            case TypeCategory.PrimitiveData:
                return SdkPlutusData;
            case TypeCategory.Option:
                string inner = type.OptionInnerType != null
                    ? GetCSharpTypeName(type.OptionInnerType)
                    : SdkPlutusData;
                return $"global::Chrysalis.Codec.Types.CborOption<{inner}>";
            case TypeCategory.List:
                string elem = type.ListElementType != null
                    ? GetCSharpTypeName(type.ListElementType)
                    : SdkPlutusData;
                return $"global::Chrysalis.Codec.Types.CborList<{elem}>";
            case TypeCategory.Map:
                return $"global::Chrysalis.Codec.Types.Cardano.Core.Common.PlutusMap<{GetCSharpTypeName(type.MapKeyType!)}, {GetCSharpTypeName(type.MapValueType!)}>";
            case TypeCategory.Union:
                return "I" + type.TypeName;
            case TypeCategory.SingleConstructor:
            case TypeCategory.Tuple:
                return type.TypeName;
            case TypeCategory.Ref:
                return GetCSharpTypeName(type.Target!);
            default:
                return SdkPlutusData;
        }
    }

    /// <summary>
    /// Returns the C# type for an inline schema node (field-level).
    /// </summary>
    public string GetCSharpTypeForSchema(SchemaNode schema) => GetCSharpTypeName(GetTypeForSchema(schema));

    /// <summary>
    /// Returns the type of an inline schema node (field-level).
    /// </summary>
    public ResolvedType GetTypeForSchema(SchemaNode schema)
    {
        if (schema.Ref != null)
        {
            return GetTypeForRef(schema.Ref);
        }

        if (schema.DataType == "bytes")
        {
            return new ResolvedType { Category = TypeCategory.PrimitiveBytes };
        }

        if (schema.DataType == "integer")
        {
            return new ResolvedType { Category = TypeCategory.PrimitiveInteger };
        }

        return schema.DataType is null or "list" or "map" or "constructor" || IsBuiltin(schema.DataType)
            ? new ResolvedType { Category = TypeCategory.PrimitiveData }
            : throw new InvalidOperationException($"A schema has dataType '{schema.DataType}', which is not Plutus data in CIP-57; use bytes, integer, list, map or constructor.");
    }

    // The types of the script's own machine, which CIP-57 lists beside those of Plutus data. No Plutus data has one, so what a schema says of it is opaque: PlutusData.
    internal static bool IsBuiltin(string? dataType) => dataType is "#unit" or "#boolean" or "#integer" or "#bytes" or "#string" or "#pair" or "#list";

    /// <summary>
    /// Returns the builtin type that a schema, the definition it refers to or an arm of its anyOf is of, each node read once; null for Plutus data.
    /// </summary>
    public string? BuiltinType(SchemaNode schema)
    {
        HashSet<SchemaNode> seen = [];
        return Of(schema);

        string? Of(SchemaNode node) => !seen.Add(node) ? null
            : ResolveRef(node.Ref) is { } defKey && _definitions.TryGetValue(defKey, out SchemaNode? definition) ? Of(definition)
            : IsBuiltin(node.DataType) ? node.DataType
            : node.AnyOf?.Select(Of).FirstOrDefault(static type => type is not null);
    }
}
