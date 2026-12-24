using System.Text;

namespace Chrysalis.Codec.CodeGen;

public sealed partial class CborSerializerCodeGen
{
    private sealed class ContainerEmitter : ICborSerializerEmitter
    {
        public StringBuilder EmitReader(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            if (metadata.Properties.Count == 0)
            {
                return sb;
            }

            _ = Emitter.EmitCborReaderInstance(sb, "data");

            if (metadata.IsRecordStruct)
            {
                _ = Emitter.EmitLazyContainerReader(sb, metadata);
            }
            else
            {
                SerializablePropertyMetadata prop = metadata.Properties[0];
                _ = Emitter.EmitTagReader(sb, metadata.CborTag, metadata.FullyQualifiedName);
                string propName = $"{metadata.BaseIdentifier}{Emitter.ToLocalPart(prop.PropertyName)}";
                _ = Emitter.EmitSerializablePropertyReader(sb, prop, propName, metadata.FullyQualifiedName);
                _ = sb.AppendLine($"var result = new {metadata.FullyQualifiedName}({propName});");
                _ = Emitter.EmitReaderValidationAndResult(sb, metadata, "result");
            }

            return sb;
        }

        public StringBuilder EmitWriter(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            if (metadata.Properties.Count == 0)
            {
                return sb;
            }

            _ = Emitter.EmitPreservedRawWriter(sb);
            _ = Emitter.EmitWriterValidation(sb, metadata);
            SerializablePropertyMetadata prop = metadata.Properties[0];
            _ = Emitter.EmitTagWriter(sb, metadata.CborTag);
            _ = Emitter.EmitSerializablePropertyWriter(sb, prop);

            return sb;
        }
    }
}
