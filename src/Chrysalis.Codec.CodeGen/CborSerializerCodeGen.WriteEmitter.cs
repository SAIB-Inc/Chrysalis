using System.Text;

namespace Chrysalis.Codec.CodeGen;

public sealed partial class CborSerializerCodeGen
{
    internal static partial class Emitter
    {
        public static StringBuilder EmitSerializableTypeWriter(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            string xmlSafeId = metadata.Indentifier.Replace("<", "{").Replace(">", "}");
            _ = sb.AppendLine($"/// <summary>");
            _ = sb.AppendLine($"/// Serializes a <see cref=\"{xmlSafeId}\"/> instance to CBOR format.");
            _ = sb.AppendLine($"/// </summary>");
            _ = sb.AppendLine($"/// <param name=\"output\">The output buffer to serialize to.</param>");
            _ = sb.AppendLine($"/// <param name=\"data\">The <see cref=\"{xmlSafeId}\"/> instance to serialize.</param>");
            _ = sb.AppendLine($"public static new void Write(IBufferWriter<byte> output, {metadata.FullyQualifiedName} data)");
            _ = sb.AppendLine("{");
            _ = EmitSelfContainingWriteGuard(sb, metadata);
            _ = sb.AppendLine($"var writer = new CborWriter(output);");
            ICborSerializerEmitter emitter = GetEmitter(metadata);
            _ = emitter.EmitWriter(sb, metadata);
            _ = sb.AppendLine("}");

            return sb;
        }

        public static StringBuilder EmitSerializablePropertyWriter(StringBuilder sb, SerializablePropertyMetadata metadata)
            => EmitSerializablePropertyWriter(sb, metadata, DataMember(metadata));

        public static string DataMember(SerializablePropertyMetadata prop) => $"data.{prop.PropertyName}";

        public static StringBuilder EmitSerializablePropertyWriter(StringBuilder sb, SerializablePropertyMetadata metadata, string propertyName, int nilPosition = 0)
        {

            // Special handling for CborLabel's Value property
            if (metadata.PropertyName == "Value" && metadata.PropertyType == "object")
            {
                _ = sb.AppendLine($"switch ({propertyName})");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine("    case int i:");
                _ = sb.AppendLine("        writer.WriteInt32(i);");
                _ = sb.AppendLine("        break;");
                _ = sb.AppendLine("    case long l:");
                _ = sb.AppendLine("        writer.WriteInt64(l);");
                _ = sb.AppendLine("        break;");
                _ = sb.AppendLine("    case string s:");
                _ = sb.AppendLine("        writer.WriteString(s);");
                _ = sb.AppendLine("        break;");
                _ = sb.AppendLine("    default:");
                _ = sb.AppendLine($"        throw CborError.Validation(-1, \"{metadata.PropertyName}\", \"integer or text string\", {propertyName}?.GetType().FullName ?? \"null\");");
                _ = sb.AppendLine("}");
                return sb;
            }

            if (metadata.IsNullable)
            {
                // ReadOnlyMemory<byte> is a value type and cannot be null;
                // use Length == 0 as the sentinel for CBOR null when the C# type is non-nullable.
                bool isValueTypeMemory = !metadata.IsTypeNullable && IsReadOnlyMemoryByteType(metadata.PropertyTypeFullName);
                string nullCheck = isValueTypeMemory
                    ? $"{propertyName}.Length == 0"
                    : $"{propertyName} is null";
                _ = sb.AppendLine($"if ({nullCheck})");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"writer.WriteNull();");
                _ = sb.AppendLine("}");
                _ = sb.AppendLine($"else");
                _ = sb.AppendLine("{");
            }

            if (metadata.IsTypeNullable)
            {
                _ = sb.AppendLine($"if ({propertyName} is not null)");
                _ = sb.AppendLine("{");
                _ = EmitPrimitiveOrObjectWriter(sb, metadata, propertyName);
                _ = sb.AppendLine("}");
                if (nilPosition > 0)
                {
                    // A later member is written, so this one keeps its place as null.
                    _ = sb.AppendLine($"else if (propCount > {nilPosition})");
                    _ = sb.AppendLine("{");
                    _ = sb.AppendLine("writer.WriteNull();");
                    _ = sb.AppendLine("}");
                }
            }
            else
            {
                _ = EmitPrimitiveOrObjectWriter(sb, metadata, propertyName);
            }

            if (metadata.IsNullable)
            {
                _ = sb.AppendLine("}");
            }

            _ = sb.AppendLine();

            return sb;
        }

        public static StringBuilder EmitPrimitivePropertyWriter(StringBuilder sb, string type, string propertyName, int? size = null)
        {
            bool isNullable = type.Contains("?");
            type = type.Replace("?", "");
            switch (type)
            {
                case "bool":
                    _ = sb.AppendLine(isNullable
                        ? $"writer.WriteBoolean({propertyName}.Value);"
                        : $"writer.WriteBoolean({propertyName});");
                    break;
                case "int":
                    _ = sb.AppendLine(isNullable
                        ? $"writer.WriteInt32({propertyName}.Value);"
                        : $"writer.WriteInt32({propertyName});");
                    break;
                case "uint":
                case "ushort":
                    _ = sb.AppendLine(isNullable
                        ? $"writer.WriteUInt32({propertyName}.Value);"
                        : $"writer.WriteUInt32({propertyName});");
                    break;
                case "long":
                    _ = sb.AppendLine(isNullable
                        ? $"writer.WriteInt64({propertyName}.Value);"
                        : $"writer.WriteInt64({propertyName});");
                    break;
                case "ulong":
                    _ = sb.AppendLine(isNullable
                        ? $"writer.WriteUInt64({propertyName}.Value);"
                        : $"writer.WriteUInt64({propertyName});");
                    break;
                case "float":
                    _ = sb.AppendLine(isNullable
                        ? $"writer.WriteSingle({propertyName}.Value);"
                        : $"writer.WriteSingle({propertyName});");
                    break;
                case "double":
                    _ = sb.AppendLine(isNullable
                        ? $"writer.WriteDouble({propertyName}.Value);"
                        : $"writer.WriteDouble({propertyName});");
                    break;
                case "decimal":
                    _ = sb.AppendLine(isNullable
                        ? $"writer.WriteDecimal({propertyName}.Value);"
                        : $"writer.WriteDecimal({propertyName});");
                    break;
                case "string":
                    _ = sb.AppendLine($"writer.WriteString({propertyName});");
                    break;
                case "byte[]?":
                case "byte[]":
                    EmitByteStringWriter(sb, propertyName, $"{propertyName}.AsSpan()", $"{propertyName}.Length", size);
                    break;
                case "ReadOnlyMemory<byte>?":
                case "ReadOnlyMemory<byte>":
                case "System.ReadOnlyMemory<byte>?":
                case "System.ReadOnlyMemory<byte>":
                case "global::System.ReadOnlyMemory<byte>?":
                case "global::System.ReadOnlyMemory<byte>":
                    string spanAccess = isNullable ? $"{propertyName}.Value.Span" : $"{propertyName}.Span";
                    string lengthAccess = isNullable ? $"{propertyName}.Value.Length" : $"{propertyName}.Length";
                    EmitByteStringWriter(sb, spanAccess, spanAccess, lengthAccess, size);
                    break;
                case "CborEncodedValue":
                case "Chrysalis.Codec.Types.CborEncodedValue":
                case "global::Chrysalis.Codec.Types.CborEncodedValue":
                    {
                        string encodedSpan = isNullable ? $"{propertyName}.Value.Value.Span" : $"{propertyName}.Value.Span";
                        _ = sb.AppendLine("writer.WriteSemanticTag(24);");
                        _ = sb.AppendLine($"writer.WriteByteString({encodedSpan});");
                        break;
                    }
                case "CborAny":
                case "Chrysalis.Codec.Types.CborAny":
                case "global::Chrysalis.Codec.Types.CborAny":
                    _ = sb.AppendLine($"writer.BufferWriter.Write({propertyName}.Raw.Span);");
                    break;
                case "CborLabel":
                case "Chrysalis.Codec.Types.CborLabel":
                case "global::Chrysalis.Codec.Types.CborLabel":
                    _ = sb.AppendLine($"switch ({propertyName}.Value)");
                    _ = sb.AppendLine("{");
                    _ = sb.AppendLine("    case int i:");
                    _ = sb.AppendLine("        writer.WriteInt32(i);");
                    _ = sb.AppendLine("        break;");
                    _ = sb.AppendLine("    case long l:");
                    _ = sb.AppendLine("        writer.WriteInt64(l);");
                    _ = sb.AppendLine("        break;");
                    _ = sb.AppendLine("    case string s:");
                    _ = sb.AppendLine("        writer.WriteString(s);");
                    _ = sb.AppendLine("        break;");
                    _ = sb.AppendLine("    default:");
                    _ = sb.AppendLine($"        throw CborError.Validation(-1, \"CborLabel\", \"integer or text string\", {propertyName}.Value?.GetType().FullName ?? \"null\");");
                    _ = sb.AppendLine("}");
                    break;
                default:
                    break;
            }

            return sb;
        }

        // A byte string longer than size is written as an indefinite byte string of size-byte chunks.
        private static void EmitByteStringWriter(StringBuilder sb, string value, string span, string length, int? size)
        {
            if (size is null)
            {
                _ = sb.AppendLine($"writer.WriteByteString({value});");
                return;
            }

            _ = sb.AppendLine($"if ({length} > {size})");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine($"output.GetSpan(1)[0] = 0x5F; output.Advance(1);");
            _ = sb.AppendLine($"for (int _i = 0; _i < {length}; _i += {size})");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine($"    int _len = Math.Min({size}, {length} - _i);");
            _ = sb.AppendLine($"    writer.WriteByteString({span}.Slice(_i, _len));");
            _ = sb.AppendLine("}");
            _ = sb.AppendLine($"output.GetSpan(1)[0] = 0xFF; output.Advance(1);");
            _ = sb.AppendLine("}");
            _ = sb.AppendLine("else");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine($"writer.WriteByteString({value});");
            _ = sb.AppendLine("}");
        }

        public static StringBuilder EmitObjectPropertyWriter(StringBuilder sb, SerializablePropertyMetadata metadata, string propertyName)
        {
            if (metadata.IsList)
            {
                if (metadata.ListItemTypeFullName is null || metadata.ListItemType is null)
                {
                    throw new InvalidOperationException($"List item type is null for property {metadata.PropertyName}");
                }

                // Check attribute, runtime flag, or tracked indefinite state
                _ = sb.AppendLine($"bool useIndefiniteFor{metadata.PropertyName} = {(metadata.IsIndefinite ? "true" : "false")} || ");
                _ = sb.AppendLine($"    Chrysalis.Codec.Serialization.IndefiniteStateTracker.IsIndefinite({propertyName});");
                _ = sb.AppendLine($"int {metadata.PropertyName}ArraySize;");
                _ = sb.AppendLine($"if (useIndefiniteFor{metadata.PropertyName})");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"    {metadata.PropertyName}ArraySize = -1;");
                _ = sb.AppendLine($"    writer.WriteBeginArray(-1);");
                _ = sb.AppendLine("}");
                _ = sb.AppendLine("else");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"    {metadata.PropertyName}ArraySize = {propertyName}.Count();");
                _ = sb.AppendLine($"    writer.WriteBeginArray({metadata.PropertyName}ArraySize);");
                _ = sb.AppendLine("}");

                _ = sb.AppendLine($"foreach (var item in {propertyName})");
                _ = sb.AppendLine("{");
                _ = metadata.IsListItemTypeOpenGeneric
                    ? EmitGenericWithTypeParamsWriter(sb, metadata.ListItemType, $"item")
                    : IsPrimitiveType(metadata.ListItemTypeFullName)
                        ? EmitPrimitivePropertyWriter(sb, metadata.ListItemTypeFullName, "item", metadata.Size)
                        : sb.AppendLine($"{metadata.ListItemTypeFullName}.Write(output, ({metadata.ListItemTypeFullName})item);");


                _ = sb.AppendLine("}");
                _ = sb.AppendLine($"writer.WriteEndArray({metadata.PropertyName}ArraySize);");

                return sb;
            }

            if (metadata.IsMap)
            {
                if (metadata.MapKeyTypeFullName is null || metadata.MapValueTypeFullName is null)
                {
                    throw new InvalidOperationException($"Map key or value type is null for property {metadata.PropertyName}");
                }

                // Check attribute, runtime flag, or tracked indefinite state
                _ = sb.AppendLine($"bool useIndefiniteMapFor{metadata.PropertyName} = {(metadata.IsIndefinite ? "true" : "false")} || ");
                _ = sb.AppendLine($"    Chrysalis.Codec.Serialization.IndefiniteStateTracker.IsIndefinite({propertyName});");
                _ = sb.AppendLine($"int {metadata.PropertyName}MapSize;");
                _ = sb.AppendLine($"if (useIndefiniteMapFor{metadata.PropertyName})");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"    {metadata.PropertyName}MapSize = -1;");
                _ = sb.AppendLine($"    writer.WriteBeginMap(-1);");
                _ = sb.AppendLine("}");
                _ = sb.AppendLine("else");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"    {metadata.PropertyName}MapSize = {propertyName}.Count();");
                _ = sb.AppendLine($"    writer.WriteBeginMap({metadata.PropertyName}MapSize);");
                _ = sb.AppendLine("}");

                _ = sb.AppendLine($"foreach (var kvp in {propertyName})");
                _ = sb.AppendLine("{");

                _ = metadata.IsMapKeyTypeOpenGeneric
                    ? EmitGenericWithTypeParamsWriter(sb, metadata.MapKeyTypeFullName, $"kvp.Key")
                    : IsPrimitiveType(metadata.MapKeyTypeFullName)
                        ? EmitPrimitivePropertyWriter(sb, metadata.MapKeyTypeFullName, $"kvp.Key", metadata.Size)
                        : sb.AppendLine($"{metadata.MapKeyTypeFullName}.Write(output, ({metadata.MapKeyTypeFullName})kvp.Key);");

                _ = metadata.IsMapValueTypeOpenGeneric
                    ? EmitGenericWithTypeParamsWriter(sb, metadata.MapValueTypeFullName, $"kvp.Value")
                    : IsPrimitiveType(metadata.MapValueTypeFullName)
                        ? EmitPrimitivePropertyWriter(sb, metadata.MapValueTypeFullName, $"kvp.Value", metadata.Size)
                        : sb.AppendLine($"{metadata.MapValueTypeFullName}.Write(output, ({metadata.MapValueTypeFullName})kvp.Value);");

                _ = sb.AppendLine("}");
                _ = sb.AppendLine($"writer.WriteEndMap({metadata.PropertyName}MapSize);");
                return sb;
            }

            string nonNullWriteType = metadata.NonNullableTypeFullName;
            _ = metadata.IsOpenGeneric
                ? EmitGenericWithTypeParamsWriter(sb, metadata.PropertyTypeFullName, propertyName)
                : sb.AppendLine($"{nonNullWriteType}.Write(output, ({nonNullWriteType}){propertyName});");

            return sb;
        }

        public static StringBuilder EmitTagWriter(StringBuilder sb, int? tag)
        {
            if (tag.HasValue && tag.Value >= 0)
            {
                _ = sb.AppendLine($"writer.WriteSemanticTag((ulong){tag});");
            }

            return sb;
        }

        public static StringBuilder EmitSerializableTypeValidatorWriter(StringBuilder sb, SerializableTypeMetadata metadata, string propertyName)
        {
            if (metadata.Validator is not null)
            {
                _ = sb.AppendLine($"{metadata.Validator} validator = new();");
                _ = sb.AppendLine($"if (!validator.Validate({propertyName})) throw __CborValidationError(-1);");
            }

            return sb;
        }

        public static StringBuilder EmitGenericWithTypeParamsWriter(StringBuilder sb, string type, string propertyName)
        {
            _ = sb.AppendLine($"{GenericSerializationUtilFullname}.Write<{type}>(output, {propertyName});");
            return sb;
        }

        public static StringBuilder EmitGenericWriter(StringBuilder sb, string type)
        {
            _ = sb.AppendLine($"{GenericSerializationUtilFullname}.Write(output, {type});");
            return sb;
        }

        public static StringBuilder EmitPrimitiveOrObjectWriter(StringBuilder sb, SerializablePropertyMetadata metadata, string propertyName)
        {
            _ = metadata.IsOpenGeneric
                ? EmitGenericWithTypeParamsWriter(sb, metadata.PropertyType, propertyName)
                : IsPrimitiveType(metadata.PropertyType)
                    ? EmitPrimitivePropertyWriter(sb, metadata.PropertyType, propertyName, metadata.Size)
                    : EmitObjectPropertyWriter(sb, metadata, propertyName);

            return sb;
        }

        public static StringBuilder EmitCustomListWriter(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            _ = EmitPropertyCountWriter(sb, metadata, DataMember).AppendLine();
            if (!(metadata.SerializationType == SerializationType.Constr && (metadata.CborIndex is null || metadata.CborIndex < 0)))
            {
                // Track array size for WriteEndArray
                _ = sb.AppendLine("int _arraySize;");
                if (metadata.IsIndefinite)
                {
                    _ = sb.AppendLine("_arraySize = -1;");
                    _ = sb.AppendLine($"writer.WriteBeginArray(-1);");
                }
                else if (metadata.IsDefinite)
                {
                    _ = sb.AppendLine("_arraySize = propCount;");
                    _ = sb.AppendLine($"writer.WriteBeginArray(propCount);");
                }
                else
                {
                    _ = sb.AppendLine($"bool useIndefinite = data.IsIndefinite;");
                    _ = sb.AppendLine("if (useIndefinite)");
                    _ = sb.AppendLine("{");
                    _ = sb.AppendLine("    _arraySize = -1;");
                    _ = sb.AppendLine("    writer.WriteBeginArray(-1);");
                    _ = sb.AppendLine("}");
                    _ = sb.AppendLine("else");
                    _ = sb.AppendLine("{");
                    _ = sb.AppendLine("    _arraySize = propCount;");
                    _ = sb.AppendLine("    writer.WriteBeginArray(propCount);");
                    _ = sb.AppendLine("}");
                }
            }

            _ = EmitFieldWriters(sb, metadata, DataMember);

            if (!(metadata.SerializationType == SerializationType.Constr && (metadata.CborIndex is null || metadata.CborIndex < 0)))
            {
                _ = sb.AppendLine($"writer.WriteEndArray(_arraySize);");
            }

            return sb;
        }

        public static StringBuilder EmitWriterValidation(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            if (metadata.Validator is not null)
            {
                _ = sb.AppendLine($"{metadata.Validator} validator = new();");
                _ = sb.AppendLine("if (!validator.Validate(data)) throw __CborValidationError(-1);");
            }

            return sb;
        }

        // A [CborList] [CborIndex(n)] record writes its first member as the index: any other value is refused, never written.
        public static StringBuilder EmitIndexCheck(StringBuilder sb, SerializableTypeMetadata metadata, Func<SerializablePropertyMetadata, string> value)
        {
            if (IndexMember(metadata) is { } first)
            {
                _ = sb.AppendLine($"if ({value(first)} != {metadata.CborIndex}) throw CborError.Validation(-1, \"{metadata.FullyQualifiedName}.{first.PropertyName}\", \"index {metadata.CborIndex}\", \"index \" + {value(first)}.ToString(global::System.Globalization.CultureInfo.InvariantCulture));");
            }

            return sb;
        }

        public static SerializablePropertyMetadata? IndexMember(SerializableTypeMetadata metadata) =>
            metadata.SerializationType == SerializationType.List && metadata.CborIndex is >= 0
            && metadata.Properties.Count > 0 && metadata.Properties[0].PropertyTypeFullName is "int" or "long" or "uint" or "ulong"
                ? metadata.Properties[0]
                : null;

        public static StringBuilder EmitPreservedRawWriter(StringBuilder sb)
        {
            // V2: Raw is non-nullable ReadOnlyMemory<byte>, check Length > 0
            _ = sb.AppendLine($"if (data.Raw.Length > 0)");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine($"output.Write(data.Raw.Span);");
            _ = sb.AppendLine("return;");
            _ = sb.AppendLine("}");
            return sb;
        }

        // A list is written up to its last member that is set. A member that is left out when null and has a later member is written as null in its place,
        // so that no later member moves a place. Only a list type that has such a member is emitted this way: every other list, constr and map is emitted as before.
        public static bool WritesNilInPlace(SerializableTypeMetadata metadata) =>
            metadata.SerializationType == SerializationType.List
            && metadata.Properties.Take(metadata.Properties.Count - 1).Any(static property => property.IsOmittedWhenNull);

        public static StringBuilder EmitFieldWriters(StringBuilder sb, SerializableTypeMetadata metadata, Func<SerializablePropertyMetadata, string> value)
        {
            bool nilInPlace = WritesNilInPlace(metadata);
            for (int index = 0; index < metadata.Properties.Count; index++)
            {
                SerializablePropertyMetadata prop = metadata.Properties[index];
                // The place (1 for the first) of a member that is left out when null and is not the last; 0 for every other member.
                int nilPosition = nilInPlace && prop.IsOmittedWhenNull && index < metadata.Properties.Count - 1 ? index + 1 : 0;
                _ = EmitSerializablePropertyWriter(sb, prop, value(prop), nilPosition);
            }

            return sb;
        }

        public static StringBuilder EmitPropertyCountWriter(StringBuilder sb, SerializableTypeMetadata metadata, Func<SerializablePropertyMetadata, string> value)
        {
            // [CborDefinite] List types always write all fields (null for missing)
            if (metadata.IsDefinite && metadata.SerializationType == SerializationType.List)
            {
                int fixedSize = metadata.DefiniteSize ?? metadata.Properties.Count;
                _ = sb.AppendLine($"int propCount = {fixedSize};");
                return sb;
            }

            if (WritesNilInPlace(metadata))
            {
                // The count runs to the last member that is set; the members up to the last one that is always written count in any case.
                int counted = metadata.Properties.Count;
                while (counted > 0 && metadata.Properties[counted - 1].IsOmittedWhenNull)
                {
                    counted--;
                }

                _ = sb.AppendLine($"int propCount = {counted};");
                for (int index = counted; index < metadata.Properties.Count; index++)
                {
                    _ = sb.AppendLine($"if ({value(metadata.Properties[index])} is not null) propCount = {index + 1};");
                }

                return sb;
            }

            _ = sb.AppendLine($"int propCount = 0;");

            foreach (SerializablePropertyMetadata prop in metadata.Properties)
            {
                _ = prop.IsOmittedWhenNull
                    ? sb.AppendLine($"if ({value(prop)} is not null) propCount++;")
                    : sb.AppendLine("propCount++;");
            }

            return sb;
        }
    }
}