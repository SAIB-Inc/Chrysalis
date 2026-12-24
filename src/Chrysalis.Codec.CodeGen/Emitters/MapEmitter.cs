using System.Globalization;
using System.Text;

namespace Chrysalis.Codec.CodeGen;

public sealed partial class CborSerializerCodeGen
{
    private sealed class MapEmitter : ICborSerializerEmitter
    {
        public StringBuilder EmitReader(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            _ = Emitter.EmitCborReaderInstance(sb, "data");

            if (metadata.IsRecordStruct)
            {
                _ = Emitter.EmitLazyMapReader(sb, metadata);
            }
            else
            {
                _ = Emitter.EmitTagReader(sb, metadata.CborTag, metadata.FullyQualifiedName);
                bool isIntKey = metadata.Properties[0].PropertyKeyInt is not null;

                _ = sb.AppendLine("reader.ReadBeginMap();");
                _ = sb.AppendLine("int mapSize = reader.ReadSize();");
                _ = sb.AppendLine($"Dictionary<{(isIntKey ? "int" : "string")}, object> resultMap = new({Emitter.ClampedCapacity("mapSize")});");

                _ = sb.AppendLine("bool isIndefiniteMap = mapSize == -1;");
                _ = sb.AppendLine("int mapRemaining = mapSize;");

                _ = sb.AppendLine("while (isIndefiniteMap ? (reader.Buffer.Length > 0 && reader.Buffer[0] != 0xFF) : mapRemaining > 0)");
                _ = sb.AppendLine("{");

                _ = sb.AppendLine("int keyOffset = data.Length - reader.Buffer.Length;");
                _ = isIntKey
                    ? sb.AppendLine($"int key = reader.ReadInt32();")
                    : sb.AppendLine($"string key = reader.ReadString();");

                _ = sb.AppendLine($"if (resultMap.ContainsKey(key)) throw CborError.Decode(data, keyOffset, \"{metadata.FullyQualifiedName}\", \"unique field key\", key);");
                _ = sb.AppendLine($"object value = null;");

                _ = sb.AppendLine("switch (key)");
                _ = sb.AppendLine("{");
                foreach (SerializablePropertyMetadata prop in metadata.Properties)
                {
                    _ = sb.AppendLine($"case {KeyLiteral(prop)}:");
                    _ = sb.AppendLine("{");
                    _ = Emitter.EmitMapValueReader(sb, prop, metadata.FullyQualifiedName);
                    _ = sb.AppendLine("break;");
                    _ = sb.AppendLine("}");
                }
                _ = sb.AppendLine("default:");
                _ = sb.AppendLine("reader.ReadDataItem();");
                _ = sb.AppendLine("break;");
                _ = sb.AppendLine("}");

                _ = sb.AppendLine($"resultMap.Add(key, value);");
                _ = sb.AppendLine($"if (mapSize > 0) mapRemaining--;");
                _ = sb.AppendLine("}");

                _ = Emitter.EmitBreak(sb, "isIndefiniteMap", metadata.FullyQualifiedName, "map");

                // A required key that never arrived is refused here, as the record struct and the list refuse it.
                foreach (SerializablePropertyMetadata prop in metadata.Properties)
                {
                    if (prop.IsRequired)
                    {
                        _ = sb.AppendLine($"if (!resultMap.ContainsKey({KeyLiteral(prop)})) throw CborError.Decode(data, data.Length - reader.Buffer.Length, \"{metadata.FullyQualifiedName}.{prop.PropertyName}\", \"required field\", \"missing\");");
                    }
                }

                _ = sb.AppendLine($"{metadata.FullyQualifiedName} result = new {metadata.FullyQualifiedName}(");

                // A record passes its members in its parameters' order, a class each to the constructor parameter of its name (Parser.InConstructorOrder).
                List<SerializablePropertyMetadata> arguments = [.. metadata.Properties.OrderBy(p => p.CreateParameterOrder)];
                for (int i = 0; i < arguments.Count; i++)
                {
                    SerializablePropertyMetadata prop = arguments[i];
                    _ = sb.Append($"resultMap.TryGetValue({KeyLiteral(prop)}, out var {prop.PropertyName}Value) ? ({prop.PropertyTypeFullName}){prop.PropertyName}Value : default");
                    _ = sb.AppendLine($"{(i == arguments.Count - 1 ? "" : ",")}");
                }

                _ = sb.AppendLine(");");

                _ = sb.AppendLine("if (isIndefiniteMap)");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine("    result.IsIndefinite = true;");
                _ = sb.AppendLine("}");

                _ = Emitter.EmitReaderValidationAndResult(sb, metadata, "result");

                // The key as C# text: the number, or the string in quotes.
                string KeyLiteral(SerializablePropertyMetadata property) => isIntKey
                    ? property.PropertyKeyInt?.ToString(CultureInfo.InvariantCulture)!
                    : $"\"{Emitter.EscapeStringLiteral(property.PropertyKeyString ?? "")}\"";
            }

            return sb;
        }

        public StringBuilder EmitWriter(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            _ = Emitter.EmitPreservedRawWriter(sb);
            _ = Emitter.EmitWriterValidation(sb, metadata);
            _ = Emitter.EmitTagWriter(sb, metadata.CborTag);
            _ = Emitter.EmitPropertyCountWriter(sb, metadata, Emitter.DataMember).AppendLine();
            bool isIntKey = metadata.Properties[0].PropertyKeyInt is not null;

            _ = sb.AppendLine($"bool useIndefinite = {(metadata.IsIndefinite ? "true" : "false")} || data.IsIndefinite;");
            _ = sb.AppendLine("int _mapSize;");
            _ = sb.AppendLine("if (useIndefinite)");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine("    _mapSize = -1;");
            _ = sb.AppendLine("    writer.WriteBeginMap(-1);");
            _ = sb.AppendLine("}");
            _ = sb.AppendLine("else");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine("    _mapSize = propCount;");
            _ = sb.AppendLine("    writer.WriteBeginMap(propCount);");
            _ = sb.AppendLine("}");

            foreach (SerializablePropertyMetadata prop in metadata.Properties)
            {
                string writeKey = isIntKey
                    ? $"writer.WriteInt32({prop.PropertyKeyInt?.ToString(CultureInfo.InvariantCulture)});"
                    : $"writer.WriteString(\"{Emitter.EscapeStringLiteral(prop.PropertyKeyString ?? "")}\");";

                if (prop.IsOmittedWhenNull)
                {
                    _ = sb.AppendLine($"if (data.{prop.PropertyName} is not null)");
                    _ = sb.AppendLine("{");
                    _ = sb.AppendLine(writeKey);
                    _ = Emitter.EmitSerializablePropertyWriter(sb, prop);
                    _ = sb.AppendLine("}");
                }
                else
                {
                    _ = sb.AppendLine(writeKey);
                    _ = Emitter.EmitSerializablePropertyWriter(sb, prop);
                }
            }
            _ = sb.AppendLine($"writer.WriteEndMap(_mapSize);");

            return sb;
        }
    }
}
