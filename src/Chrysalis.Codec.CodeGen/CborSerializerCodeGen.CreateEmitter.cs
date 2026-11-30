using System.Globalization;
using System.Text;

namespace Chrysalis.Codec.CodeGen;

public sealed partial class CborSerializerCodeGen
{
    internal static partial class Emitter
    {
        public static StringBuilder EmitCreateMethod(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            if (metadata.SerializationType == SerializationType.Union)
            {
                return sb;
            }

            // Build parameter list
            List<string> requiredParams = [];
            List<string> optionalParams = [];

            foreach (SerializablePropertyMetadata prop in metadata.Properties.OrderBy(property => property.CreateParameterOrder))
            {
                string paramName = ToCamelCase(prop.PropertyName);
                string paramType = prop.PropertyTypeFullName;

                if (metadata.SerializationType == SerializationType.Map && prop.IsTypeNullable)
                {
                    optionalParams.Add($"{paramType} {paramName} = default");
                }
                else if (metadata.SerializationType == SerializationType.List && prop.IsTypeNullable)
                {
                    optionalParams.Add($"{paramType} {paramName} = default");
                }
                else
                {
                    requiredParams.Add($"{paramType} {paramName}");
                }
            }

            // For Constr with dynamic index, add constrIndex param
            if (metadata.SerializationType == SerializationType.Constr
                && (metadata.CborIndex is null or < 0))
            {
                requiredParams.Insert(0, "int constrIndex");
            }

            List<string> allParams = [.. requiredParams, .. optionalParams];
            string paramList = string.Join(", ", allParams);

            // Emit method
            _ = sb.AppendLine();
            _ = sb.AppendLine($"/// <summary>Creates a new <see cref=\"{metadata.Indentifier.Replace("<", "{").Replace(">", "}")}\"/> instance from values.</summary>");
            _ = sb.AppendLine($"public static {metadata.FullyQualifiedName} Create({paramList})");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine("var _createBuffer = new ArrayBufferWriter<byte>();");
            _ = sb.AppendLine("IBufferWriter<byte> output = _createBuffer;");
            _ = sb.AppendLine("var writer = new CborWriter(_createBuffer);");

            if (metadata.SerializationType == SerializationType.Container)
            {
                EmitCreateBodyContainer(sb, metadata);
            }
            else if (metadata.SerializationType == SerializationType.List)
            {
                EmitCreateBodyList(sb, metadata);
            }
            else if (metadata.SerializationType == SerializationType.Map)
            {
                EmitCreateBodyMap(sb, metadata);
            }
            else if (metadata.SerializationType == SerializationType.Constr)
            {
                EmitCreateBodyConstr(sb, metadata);
            }

            _ = sb.AppendLine($"return Read((ReadOnlyMemory<byte>)_createBuffer.WrittenMemory.ToArray());");
            _ = sb.AppendLine("}");

            return sb;
        }

        private static void EmitCreateBodyContainer(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            if (metadata.Properties.Count == 0)
            {
                return;
            }

            _ = EmitTagWriter(sb, metadata.CborTag);
            SerializablePropertyMetadata prop = metadata.Properties[0];
            string paramName = ToCamelCase(prop.PropertyName);
            _ = EmitSerializablePropertyWriter(sb, prop, paramName);
        }

        private static void EmitCreateBodyList(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            _ = EmitTagWriter(sb, metadata.CborTag);
            EmitCreateArray(sb, metadata);
        }

        // The array writer shared by lists and constrs: the count, the header, the fields and the close, as Write writes them.
        private static void EmitCreateArray(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            _ = EmitPropertyCountWriter(sb, metadata, CreateArgument);
            _ = sb.AppendLine(metadata.IsIndefinite ? "writer.WriteBeginArray(-1);" : "writer.WriteBeginArray(propCount);");
            EmitCreateFields(sb, metadata);
            _ = sb.AppendLine(metadata.IsIndefinite ? "output.GetSpan(1)[0] = 0xFF; output.Advance(1);" : "writer.WriteEndArray(propCount);");
        }

        private static void EmitCreateFields(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            foreach (SerializablePropertyMetadata prop in metadata.Properties)
            {
                _ = EmitSerializablePropertyWriter(sb, prop, CreateArgument(prop));
            }
        }

        private static void EmitCreateBodyMap(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            _ = EmitTagWriter(sb, metadata.CborTag);

            bool isIntKey = metadata.Properties[0].PropertyKeyInt is not null;

            // Count the properties that are written
            _ = EmitPropertyCountWriter(sb, metadata, CreateArgument);

            _ = sb.AppendLine("writer.WriteBeginMap(propCount);");

            foreach (SerializablePropertyMetadata prop in metadata.Properties)
            {
                string paramName = ToCamelCase(prop.PropertyName);
                string keyLiteral = isIntKey
                    ? prop.PropertyKeyInt?.ToString(CultureInfo.InvariantCulture)!
                    : $"\"{prop.PropertyKeyString}\"";
                string writeKey = isIntKey
                    ? $"writer.WriteInt32({keyLiteral});"
                    : $"writer.WriteString({keyLiteral});";

                if (prop.IsOmittedWhenNull)
                {
                    _ = sb.AppendLine($"if ({paramName} is not null)");
                    _ = sb.AppendLine("{");
                    _ = sb.AppendLine(writeKey);
                    _ = EmitSerializablePropertyWriter(sb, prop, paramName);
                    _ = sb.AppendLine("}");
                }
                else
                {
                    _ = sb.AppendLine(writeKey);
                    _ = EmitSerializablePropertyWriter(sb, prop, paramName);
                }
            }

            _ = sb.AppendLine("writer.WriteEndMap(propCount);");
        }

        private static void EmitCreateBodyConstr(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            _ = EmitTagWriter(sb, metadata.CborTag);

            bool plutus = NormalizeTypeName(metadata.FullyQualifiedName) == "Chrysalis.Codec.Types.Cardano.Core.Common.PlutusConstr";
            if (plutus)
            {
                _ = sb.AppendLine("if (constrIndex >= 128) { writer.WriteSemanticTag(102); writer.WriteBeginArray(2); writer.WriteUInt64((ulong)constrIndex); } else");
            }
            // Write constr tag
            if (metadata.CborIndex is null or < 0)
            {
                // Dynamic: use the constrIndex parameter
                _ = sb.AppendLine($"writer.WriteSemanticTag((ulong){ResolveTagExpression("constrIndex")});");
            }
            else
            {
                // Fixed: hardcode the resolved tag
                _ = sb.AppendLine($"writer.WriteSemanticTag((ulong){ResolveTag(metadata.CborIndex)});");
            }

            // Dynamic CborConstr (e.g. PlutusConstr) has a single CborList
            // property that writes its own array — skip the outer array wrapper to
            // match the Write and Read paths (WriteEmitter.cs:369, ReadEmitter.cs:58).
            bool isDynamicConstr = metadata.CborIndex is null or < 0;

            if (isDynamicConstr)
            {
                EmitCreateFields(sb, metadata);
            }
            else
            {
                EmitCreateArray(sb, metadata);
            }

            if (plutus)
            {
                _ = sb.AppendLine("if (constrIndex >= 128) writer.WriteEndArray(2);");
            }
        }

        /// <summary>
        /// Emits a runtime expression that converts a logical constructor index to a CBOR tag.
        /// </summary>
        private static string ResolveTagExpression(string varName)
            => $"({varName} > 6 ? 1280 - 7 + {varName} : 121 + {varName})";

        private static string CreateArgument(SerializablePropertyMetadata prop) => ToCamelCase(prop.PropertyName);

        // Names used as local variables in the generated Create() body
        private static readonly HashSet<string> CreateReservedNames =
            ["output", "writer", "buffer", "propCount", "_createBuffer"];

        private static readonly HashSet<string> CSharpKeywords =
        [
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch",
            "char", "checked", "class", "const", "continue", "decimal", "default",
            "delegate", "do", "double", "else", "enum", "event", "explicit",
            "extern", "false", "finally", "fixed", "float", "for", "foreach",
            "goto", "if", "implicit", "in", "int", "interface", "internal",
            "is", "lock", "long", "namespace", "new", "null", "object",
            "operator", "out", "override", "params", "private", "protected",
            "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
            "sizeof", "stackalloc", "static", "string", "struct", "switch",
            "this", "throw", "true", "try", "typeof", "uint", "ulong",
            "unchecked", "unsafe", "ushort", "using", "virtual", "void",
            "volatile", "while", "value"
        ];

        private static string ToCamelCase(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return name;
            }

            string camel = char.ToLowerInvariant(name[0]) + name.Substring(1);
            if (CSharpKeywords.Contains(camel))
            {
                return "@" + camel;
            }

            if (CreateReservedNames.Contains(camel))
            {
                return camel + "Value";
            }

            return camel;
        }
    }
}
