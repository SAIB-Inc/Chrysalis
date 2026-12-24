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
                bool isIntKey = Emitter.IsIntKeyed(metadata);
                // A member read through its [CborUnionHint] switches on its discriminant, which may come under a later key: the loop only keeps where it starts.
                // A member or a discriminant named with @ (a keyword) leaves the member on the loop's read, the union's own, since such a name cannot follow _hintAt or _hinted in a local.
                (SerializablePropertyMetadata Member, SerializablePropertyMetadata Discriminant)[] hinted = [.. metadata.Properties
                    .Where(static prop => prop is { UnionHints.Count: > 0, IsList: false, IsMap: false, IsOpenGeneric: false } && !Emitter.IsPrimitiveType(prop.PropertyType.Replace("?", ""))
                        && prop.PropertyName[0] != '@')
                    .SelectMany(prop => metadata.Properties.Where(discriminant => discriminant.PropertyName == prop.UnionHintDiscriminantProperty && discriminant.PropertyName[0] != '@').Select(discriminant => (prop, discriminant)))];

                _ = sb.AppendLine("reader.ReadBeginMap();");
                _ = sb.AppendLine("int mapSize = reader.ReadSize();");
                _ = sb.AppendLine($"Dictionary<{(isIntKey ? "int" : "string")}, object> resultMap = new({Emitter.ClampedCapacity("mapSize")});");

                _ = sb.AppendLine("bool isIndefiniteMap = mapSize == -1;");
                _ = sb.AppendLine("int mapRemaining = mapSize;");
                foreach (SerializablePropertyMetadata member in hinted.Select(static pair => pair.Member))
                {
                    _ = sb.AppendLine($"int _hintAt{member.PropertyName} = -1;");
                }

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
                    _ = Emitter.EmitMapValueReader(sb, prop, metadata.FullyQualifiedName, hinted.Any(pair => pair.Member.PropertyName == prop.PropertyName) ? $"_hintAt{prop.PropertyName}" : null);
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

                // Each hinted member is read where it starts, through the case its discriminant names; with the discriminant absent or null, through the union's own Read.
                if (hinted.Length > 0)
                {
                    _ = sb.AppendLine("int _mapEnd = data.Length - reader.Buffer.Length;");
                    foreach ((SerializablePropertyMetadata member, SerializablePropertyMetadata discriminant) in hinted)
                    {
                        string discriminantType = discriminant.NonNullableTypeFullName;
                        _ = sb.AppendLine($"if (_hintAt{member.PropertyName} >= 0)");
                        _ = sb.AppendLine("{");
                        _ = sb.AppendLine($"reader = new CborReader(data.Span.Slice(_hintAt{member.PropertyName}));");
                        _ = sb.AppendLine($"{discriminantType}? _hinted{discriminant.PropertyName} = resultMap.TryGetValue({KeyLiteral(discriminant)}, out object _found) ? ({discriminantType}?)_found : null;");
                        _ = sb.AppendLine($"{member.PropertyTypeFullName} _hinted{member.PropertyName};");
                        _ = Emitter.EmitUnionHintReader(sb, member, $"_hinted{member.PropertyName}");
                        _ = sb.AppendLine($"resultMap[{KeyLiteral(member)}] = _hinted{member.PropertyName};");
                        _ = sb.AppendLine("}");
                    }

                    _ = sb.AppendLine("reader = new CborReader(data.Span.Slice(_mapEnd));");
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
            bool isIntKey = Emitter.IsIntKeyed(metadata);

            _ = sb.AppendLine($"bool useIndefinite = {(metadata.IsDefinite && !metadata.IsIndefinite ? "false" : metadata.IsIndefinite ? "true || data.IsIndefinite" : "false || data.IsIndefinite")};");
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
