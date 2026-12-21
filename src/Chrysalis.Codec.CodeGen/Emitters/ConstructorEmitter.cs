using System.Text;

namespace Chrysalis.Codec.CodeGen;

public sealed partial class CborSerializerCodeGen
{
    private sealed class ConstructorEmitter : ICborSerializerEmitter
    {
        public StringBuilder EmitReader(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            _ = Emitter.EmitCborReaderInstance(sb, "data");

            if (metadata.IsRecordStruct)
            {
                _ = Emitter.EmitLazyListReader(sb, metadata);
            }
            else
            {
                _ = Emitter.EmitTagReader(sb, metadata.CborTag, "tagIndex", metadata.FullyQualifiedName);
                _ = Emitter.EmitConstrTagReader(sb, metadata.CborIndex, metadata.FullyQualifiedName);
                _ = Emitter.EmitCustomListReader(sb, metadata);
            }

            return sb;
        }

        public StringBuilder EmitWriter(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            _ = Emitter.EmitPreservedRawWriter(sb);
            _ = Emitter.EmitWriterValidation(sb, metadata);
            _ = Emitter.EmitTagWriter(sb, metadata.CborTag);

            _ = metadata.CborIndex is null or < 0
                ? sb.AppendLine("CborUnionWire.WriteTag(ref writer, data.ConstrIndex);")
                : Emitter.EmitConstrTagWriter(sb, metadata.CborIndex.Value);

            _ = Emitter.EmitCustomListWriter(sb, metadata);

            return sb;
        }
    }
}
