using Chrysalis.Codec.CodeGen.Blueprint.Generation;
using Chrysalis.Codec.CodeGen.Blueprint.Models;

namespace Chrysalis.Codec.CodeGen.Blueprint.Analysis;

/// <summary>
/// Classifies a schema node into a C# type category and resolves its fields.
/// </summary>
internal sealed class TypeClassifier(SchemaResolver resolver)
{
    /// <summary>
    /// Classifies a definition into a resolved type with category and fields.
    /// </summary>
    public ResolvedType Classify(string defKey, SchemaNode schema)
    {
        string typeName = NamingConventions.TypeNameFromDefinitionKey(defKey, schema);

        if (schema.DataType == "bytes")
        {
            return new ResolvedType
            {
                DefinitionKey = defKey,
                TypeName = typeName,
                Category = TypeCategory.PrimitiveBytes
            };
        }

        if (schema.DataType == "integer")
        {
            return new ResolvedType
            {
                DefinitionKey = defKey,
                TypeName = typeName,
                Category = TypeCategory.PrimitiveInteger
            };
        }

        if (schema.DataType == "list")
        {
            return ClassifyList(defKey, typeName, schema);
        }

        if (schema.DataType == "map")
        {
            return new ResolvedType
            {
                DefinitionKey = defKey,
                TypeName = typeName,
                Category = TypeCategory.Map,
                MapKeyType = resolver.GetTypeForSchema(schema.Keys ?? new()),
                MapValueType = resolver.GetTypeForSchema(schema.Values ?? new())
            };
        }

        if (schema.AnyOf != null && schema.AnyOf.Count > 0)
        {
            return ClassifyAnyOf(defKey, typeName, schema);
        }

        if (schema.DataType != null && !SchemaResolver.IsBuiltin(schema.DataType))
        {
            throw new InvalidOperationException($"Definition '{defKey}' has dataType '{schema.DataType}', which is not Plutus data in CIP-57; use bytes, integer, list, map or constructor.");
        }

        return new ResolvedType
        {
            DefinitionKey = defKey,
            TypeName = typeName,
            Category = TypeCategory.PrimitiveData
        };
    }

    private ResolvedType ClassifyList(string defKey, string typeName, SchemaNode schema)
    {
        if (schema.Items != null && schema.Items.Count > 0)
        {
            List<ResolvedField> fields = [];
            for (int i = 0; i < schema.Items.Count; i++)
            {
                SchemaNode item = schema.Items[i];
                ResolvedType fieldType = resolver.GetTypeForSchema(item);
                string fieldName = item.Title != null
                    ? NamingConventions.SanitizeIdentifier(NamingConventions.ToPascalCase(item.Title))
                    : $"Field{i}";

                fields.Add(new ResolvedField
                {
                    Name = fieldName,
                    Order = i,
                    Type = fieldType
                });
            }

            return new ResolvedType
            {
                DefinitionKey = defKey,
                TypeName = typeName,
                Category = TypeCategory.Tuple,
                TupleFields = fields
            };
        }

        if (schema.ItemsSchema != null)
        {
            return new ResolvedType
            {
                DefinitionKey = defKey,
                TypeName = typeName,
                Category = TypeCategory.List,
                ListElementType = resolver.GetTypeForSchema(schema.ItemsSchema)
            };
        }

        return new ResolvedType
        {
            DefinitionKey = defKey,
            TypeName = typeName,
            Category = TypeCategory.List
        };
    }

    private ResolvedType ClassifyAnyOf(string defKey, string typeName, SchemaNode schema)
    {
        List<SchemaNode> constructors = schema.AnyOf!;

        if (IsBoolPattern(schema))
        {
            return new ResolvedType
            {
                DefinitionKey = defKey,
                TypeName = typeName,
                Category = TypeCategory.PrimitiveBool
            };
        }

        if (IsOptionPattern(schema))
        {
            SchemaNode someConstructor = constructors[0];
            ResolvedType? innerType = null;
            if (someConstructor.Fields != null && someConstructor.Fields.Count == 1)
            {
                SchemaNode innerField = someConstructor.Fields[0];
                innerType = resolver.GetTypeForSchema(innerField);
            }

            return new ResolvedType
            {
                DefinitionKey = defKey,
                TypeName = typeName,
                Category = TypeCategory.Option,
                OptionInnerType = innerType
            };
        }

        // CIP-57 lets an arm be any schema: with one that is not a constructor and has no index, the type is Plutus data, as every untyped schema is; each arm is still read, so a $ref without a definition or a dataType that CIP-57 lacks is refused.
        if (constructors.Any(static arm => arm.DataType != "constructor" && arm.Index is null))
        {
            foreach (SchemaNode arm in constructors)
            {
                _ = resolver.GetTypeForSchema(arm);
            }

            return new ResolvedType
            {
                DefinitionKey = defKey,
                TypeName = typeName,
                Category = TypeCategory.PrimitiveData
            };
        }

        if (constructors.Count == 1)
        {
            return ClassifySingleConstructor(defKey, typeName, constructors[0]);
        }

        return ClassifyUnion(defKey, typeName, constructors);
    }

    private ResolvedType ClassifySingleConstructor(string defKey, string typeName, SchemaNode ctor)
    {
        ResolvedConstructor rCtor = new()
        {
            Name = typeName,
            Index = ctor.Index ?? throw NoIndex(defKey, ctor),
            Fields = ResolveFields(ctor)
        };

        return new ResolvedType
        {
            DefinitionKey = defKey,
            TypeName = typeName,
            Category = TypeCategory.SingleConstructor,
            Constructors = [rCtor]
        };
    }

    private ResolvedType ClassifyUnion(string defKey, string typeName, List<SchemaNode> constructors)
    {
        List<ResolvedConstructor> resolvedCtors = [];

        foreach (SchemaNode ctor in constructors)
        {
            string ctorName = ctor.Title != null
                ? NamingConventions.SanitizeIdentifier(NamingConventions.ToPascalCase(ctor.Title))
                : $"{typeName}Variant{ctor.Index ?? 0}";

            resolvedCtors.Add(new ResolvedConstructor
            {
                Name = ctorName,
                Index = ctor.Index ?? throw NoIndex(defKey, ctor),
                Fields = ResolveFields(ctor)
            });
        }

        return new ResolvedType
        {
            DefinitionKey = defKey,
            TypeName = typeName,
            Category = TypeCategory.Union,
            Constructors = resolvedCtors
        };
    }

    private List<ResolvedField> ResolveFields(SchemaNode ctor)
    {
        List<ResolvedField> fields = [];
        if (ctor.Fields == null)
        {
            return fields;
        }

        for (int i = 0; i < ctor.Fields.Count; i++)
        {
            SchemaNode field = ctor.Fields[i];
            ResolvedType fieldType = resolver.GetTypeForSchema(field);

            string fieldName = field.Title != null
                ? NamingConventions.SanitizeIdentifier(NamingConventions.ToPascalCase(field.Title))
                : $"Field{i}";

            fields.Add(new ResolvedField
            {
                Name = fieldName,
                Order = i,
                Type = fieldType
            });
        }

        return fields;
    }

    private static InvalidOperationException NoIndex(string defKey, SchemaNode ctor) =>
        new($"Constructor '{ctor.Title}' of definition '{defKey}' has no integer index from 0 to 2147483647, which CIP-57 requires; make it \"dataType\": \"constructor\" with \"index\": <n>.");

    private static bool IsBoolPattern(SchemaNode schema)
    {
        if (schema.AnyOf == null || schema.AnyOf.Count != 2 || schema.Title != "Bool")
        {
            return false;
        }

        SchemaNode first = schema.AnyOf[0];
        SchemaNode second = schema.AnyOf[1];
        return first.Title == "False" && second.Title == "True"
            && first.Index == 0 && second.Index == 1
            && (first.Fields == null || first.Fields.Count == 0)
            && (second.Fields == null || second.Fields.Count == 0);
    }

    private static bool IsOptionPattern(SchemaNode schema)
    {
        if (schema.AnyOf == null || schema.AnyOf.Count != 2)
        {
            return false;
        }

        SchemaNode first = schema.AnyOf[0];
        SchemaNode second = schema.AnyOf[1];

        bool isSomeNone = first.Title == "Some" && second.Title == "None"
            && first.Index == 0 && second.Index == 1
            && first.Fields != null && first.Fields.Count == 1
            && (second.Fields == null || second.Fields.Count == 0);

        return isSomeNone;
    }
}
