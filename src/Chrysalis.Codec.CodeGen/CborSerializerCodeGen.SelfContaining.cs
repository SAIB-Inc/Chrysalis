using System.Text;

namespace Chrysalis.Codec.CodeGen;

public sealed partial class CborSerializerCodeGen
{
    internal static partial class Emitter
    {
        // A type is self-containing when reading or writing it can reach the same type again through eager fields,
        // so one call level is spent per nesting level (a blueprint tree, a linked chain, a record with a field of its own type).
        // Such a type starts its generated Read and Write with a check that moves the work to a fresh stack when the stack runs low or the thread has used 48 KB since its first such call.
        // The rule reads only the type's own metadata and takes no registry:
        //  S1  a class with an eager edge to its own name;
        //  S2  a union with a generated reader whose case, through nested unions, is a class with an eager edge to the union;
        //  S3  a class with a hinted field, which reads its case directly and never passes the union's reader.
        // A struct reads its fields lazily and adds no level. A list, map or option wrapper (CborList, CborMap, CborOption) is not an edge.
        internal static bool IsSelfContaining(SerializableTypeMetadata metadata) => metadata.SerializationType == SerializationType.Union
            ? metadata.UnionReader == UnionReaderKind.Generated && HoldsUnion(metadata.ChildTypes, EdgeName(metadata.FullyQualifiedName, metadata.Namespace))
            : IsClass(metadata) && metadata.Properties.Any(property => property.UnionHints.Count > 0 || HasEagerEdge(property, EdgeName(metadata.FullyQualifiedName, metadata.Namespace), metadata.Namespace));

        internal static StringBuilder EmitSelfContainingReadGuard(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            if (IsSelfContaining(metadata))
            {
                _ = sb.AppendLine("if (global::Chrysalis.Codec.Serialization.CborFreshStackWire.ShouldHop())");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"return global::Chrysalis.Codec.Serialization.CborFreshStackWire.Read<{metadata.FullyQualifiedName}>(Read, data, out bytesConsumed);");
                _ = sb.AppendLine("}");
            }

            return sb;
        }

        internal static StringBuilder EmitSelfContainingWriteGuard(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            if (IsSelfContaining(metadata))
            {
                _ = sb.AppendLine("if (global::Chrysalis.Codec.Serialization.CborFreshStackWire.ShouldHop())");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"global::Chrysalis.Codec.Serialization.CborFreshStackWire.Write<{metadata.FullyQualifiedName}>(Write, output, data);");
                _ = sb.AppendLine("return;");
                _ = sb.AppendLine("}");
            }

            return sb;
        }

        private static bool IsClass(SerializableTypeMetadata metadata) => !metadata.IsValueType && !metadata.IsRecordStruct;

        // A union holds itself when one of its cases, or a case of a nested union, is a class with an eager edge back to it.
        private static bool HoldsUnion(IEnumerable<SerializableTypeMetadata> cases, string union) => cases.Any(child => child.SerializationType == SerializationType.Union
            ? HoldsUnion(child.ChildTypes, union)
            : IsClass(child) && child.Properties.Any(property => HasEagerEdge(property, union, child.Namespace)));

        // The eager edges of a field: its own type, a list item, a map key or value, or a hinted case.
        // CborList and CborMap carry their own type name (lazy), and CborOption is a union struct, so none of them is an edge.
        private static bool HasEagerEdge(SerializablePropertyMetadata property, string target, string? ownerNamespace) =>
            Names(property.NonNullableTypeFullName, property.IsList ? property.ListItemTypeFullName : null, property.IsMap ? property.MapKeyTypeFullName : null,
                property.IsMap ? property.MapValueTypeFullName : null).Concat(property.UnionHints.Select(hint => hint.Value))
            .Any(name => EdgeName(name, ownerNamespace) == target);

        private static IEnumerable<string> Names(params string?[] names) => names.OfType<string>();

        // Source types spell a name with global:: or a namespace; the blueprint path leaves a local type bare, in the namespace of its owner.
        private static string EdgeName(string name, string? ownerNamespace)
        {
            string normalized = NormalizeTypeName(name).Replace(" ", "");
            return ownerNamespace is not null && !name.StartsWith("global::", StringComparison.Ordinal) && normalized.IndexOf('.') < 0
                ? $"{ownerNamespace}.{normalized}"
                : normalized;
        }
    }
}
