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

    public string CSharpType { get; set; } = "";

    public bool IsNullable { get; set; }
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
    private readonly HashSet<string> _inProgress = [];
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

        return _resolved;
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

        if (_inProgress.Contains(defKey))
        {
            return new ResolvedType
            {
                DefinitionKey = defKey,
                TypeName = Generation.NamingConventions.TypeNameFromDefinitionKey(defKey, schema),
                Category = TypeCategory.Ref
            };
        }

        _ = _inProgress.Add(defKey);
        ResolvedType resolved = _classifier.Classify(defKey, schema);
        _resolved[defKey] = resolved;
        _ = _inProgress.Remove(defKey);

        return resolved;
    }

    /// <summary>
    /// Decodes a $ref JSON Pointer into a definition key.
    /// </summary>
    public static string? ResolveRef(string? refPath)
    {
        const string prefix = "#/definitions/";
        if (refPath == null || !refPath.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        string defKey = refPath.Substring(prefix.Length);
        defKey = defKey.Replace("~1", "/").Replace("~0", "~");
        return defKey;
    }

    /// <summary>
    /// Returns the C# type name for a $ref path.
    /// </summary>
    public string GetCSharpTypeForRef(string? refPath) =>
        ResolveRef(refPath) is { } defKey && ResolveDefinition(defKey) is { } resolved
            ? GetCSharpTypeName(resolved)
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
            case TypeCategory.Ref:
                return type.TypeName;
            default:
                return SdkPlutusData;
        }
    }

    /// <summary>
    /// Returns the C# type for an inline schema node (field-level).
    /// </summary>
    public string GetCSharpTypeForSchema(SchemaNode schema)
    {
        if (schema.Ref != null)
        {
            return GetCSharpTypeForRef(schema.Ref);
        }

        if (schema.DataType == "bytes")
        {
            return SdkPlutusBytes;
        }

        if (schema.DataType == "integer")
        {
            return SdkPlutusBigInt;
        }

        return schema.DataType is null or "list" or "map" or "constructor"
            ? SdkPlutusData
            : throw new InvalidOperationException($"A schema has dataType '{schema.DataType}', which is not Plutus data in CIP-57; use bytes, integer, list, map or constructor.");
    }
}
