using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Chrysalis.Codec.CodeGen;

public sealed partial class CborSerializerCodeGen
{
    internal static partial class Emitter
    {
        public static DiagnosticDescriptor? EmitSerializableTypeReader(StringBuilder sb, SerializableTypeMetadata metadata, ImmutableDictionary<string, SerializableTypeMetadata>? typeRegistry, StringBuilder? structHelpers = null)
        {
            if (metadata.UnionReader == UnionReaderKind.Invalid)
            {
                return InvalidDeclaredUnionReader;
            }

            DiagnosticDescriptor? diagnostic = null;
            string xmlSafeId = metadata.Indentifier.Replace("<", "{").Replace(">", "}");
            string newMod = metadata.IsStructUnion ? "" : "new ";
            string docTarget = metadata.IsStructUnion ? $"<c>{EscapeXml(metadata.Indentifier)}</c>" : $"<see cref=\"{xmlSafeId}\"/>";

            if (metadata.UnionReader == UnionReaderKind.Generated)
            {
                _ = sb.AppendLine($"/// <summary>");
                _ = sb.AppendLine($"/// Deserializes a {docTarget} instance from CBOR-encoded bytes and reports bytes consumed.");
                _ = sb.AppendLine($"/// </summary>");
                _ = sb.AppendLine($"public static {newMod}{metadata.FullyQualifiedName} Read(ReadOnlyMemory<byte> data, out int bytesConsumed)");
                _ = sb.AppendLine("{");
                _ = EmitSelfContainingReadGuard(sb, metadata);
                if (NormalizeTypeName(metadata.FullyQualifiedName) == "Chrysalis.Codec.Types.Cardano.Core.Common.PlutusConstr")
                {
                    _ = sb.AppendLine("try { return PlutusWire.ReadConstructor(data, out bytesConsumed); }");
                    _ = sb.AppendLine("catch (global::SAIB.Cbor.CborException error) { throw CborError.Wrap(error, data, nameof(PlutusConstr), \"Plutus constructor\"); }");
                }
                else
                {
                    bool wrapStructUnion = metadata.IsStructUnion && !UnionEmitter.HasBuiltInReader(metadata);
                    if (wrapStructUnion)
                    {
                        _ = sb.AppendLine("try");
                        _ = sb.AppendLine("{");
                    }
                    ICborSerializerEmitter emitter = GetEmitter(metadata, typeRegistry);
                    _ = emitter.EmitReader(sb, metadata);
                    diagnostic = (emitter as UnionEmitter)?.ReadDiagnostic;
                    if (structHelpers is not null && emitter is UnionEmitter { StructHelpers: { } helpers }) { _ = structHelpers.Append(helpers); }
                    if (wrapStructUnion)
                    {
                        _ = sb.AppendLine("}");
                        _ = sb.AppendLine("catch (global::SAIB.Cbor.CborException error)");
                        _ = sb.AppendLine("{");
                        _ = sb.AppendLine($"throw global::Chrysalis.Codec.Serialization.CborError.Wrap(error, data, \"{NormalizeTypeName(metadata.FullyQualifiedName)}\", \"registered union shape\");");
                        _ = sb.AppendLine("}");
                    }
                }
                _ = sb.AppendLine("}");

                _ = sb.AppendLine();
            }

            _ = sb.AppendLine($"/// <summary>");
            _ = sb.AppendLine($"/// Deserializes a {docTarget} instance from CBOR-encoded bytes.");
            _ = sb.AppendLine($"/// </summary>");
            _ = sb.AppendLine($"public static {newMod}{metadata.FullyQualifiedName} Read(ReadOnlyMemory<byte> data)");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine($"return Read(data, out _);");
            _ = sb.AppendLine("}");

            if (metadata.Validator is not null)
            {
                _ = sb.AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
                _ = sb.AppendLine("private static Exception __CborValidationError(int offset)");
                _ = sb.AppendLine($"    => CborError.Validation(offset, \"{metadata.FullyQualifiedName}\", \"validator {metadata.Validator} succeeds\", \"validation failed\");");
                if (metadata.IsLazyCase)
                {
                    _ = EmitValidateView(sb, metadata);
                }
            }

            return diagnostic;
        }

        /// <summary>
        /// Emits a lazy Read() for CborList record struct types.
        /// Scans field boundaries with SkipDataItem(), stores slices in _fieldN.
        /// </summary>
        public static StringBuilder EmitLazyListReader(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            bool hasTag = metadata.CborTag.HasValue;
            bool isConstr = metadata.SerializationType == SerializationType.Constr;
            int? constrIndex = isConstr ? metadata.CborIndex ?? -1 : null;

            // Read optional semantic tag
            if (hasTag)
            {
                _ = EmitTagReader(sb, metadata.CborTag, metadata.FullyQualifiedName);
            }

            // Read constr tag if applicable
            if (isConstr && constrIndex.HasValue)
            {
                _ = EmitConstrTagReader(sb, constrIndex, metadata.FullyQualifiedName);
            }

            // Read array header
            bool needsArrayHeader = !(isConstr && (metadata.CborIndex is null || metadata.CborIndex < 0));
            bool validateSize = metadata.Validator is not null && metadata.Properties.All(property => !property.IsTypeNullable);
            string arityFailure = $"throw CborError.ArrayLength(data, _arrayStart, \"{metadata.FullyQualifiedName}\", \"array length {metadata.Properties.Count}\", arraySize);";
            if (needsArrayHeader) { EmitTupleHeader(sb, metadata); }

            // Scan field boundaries with SkipDataItem(); a [CborIndex] list reads its index member in place and refuses another index, as Write does.
            int fieldCount = metadata.Properties.Count;
            bool readsIndex = IndexMember(metadata) is not null;
            for (int i = 0; i < fieldCount; i++)
            {
                SerializablePropertyMetadata property = metadata.Properties[i];
                // A break is no field, in a definite array either, though SkipDataItem takes one where no array or map is open; LedgerText.Skip refuses it itself.
                string skipField = property.IsLedgerText
                    ? $"global::Chrysalis.Codec.Serialization.LedgerText.Skip(ref reader, data, \"{metadata.FullyQualifiedName}.{property.PropertyName}\");"
                    : $"if (!reader.Buffer.IsEmpty && reader.Buffer[0] == 0xFF) throw new global::SAIB.Cbor.CborException(\"Missing required array field.\", _s{i}); else "
                        + (i == 0 && readsIndex ? $"_index = reader.{GetPrimitiveReader(property.PropertyTypeFullName).Method}();" : "reader.SkipDataItem();");
                if (property.IsTypeNullable)
                {
                    // Guard nullable fields — they may not be present in the array
                    if (needsArrayHeader)
                    {
                        _ = sb.AppendLine($"int _s{i} = data.Length - reader.Buffer.Length;");
                        _ = sb.AppendLine($"if ((arraySize == -1 ? (reader.Buffer.Length > 0 && reader.Buffer[0] != 0xFF) : arraySize > {i}))");
                        _ = sb.AppendLine("{");
                        _ = sb.AppendLine(skipField);
                        _ = sb.AppendLine("}");
                    }
                    else
                    {
                        _ = sb.AppendLine($"int _s{i} = data.Length - reader.Buffer.Length;");
                        _ = sb.AppendLine($"if (reader.Buffer.Length > 0) {skipField}");
                    }
                }
                else
                {
                    if (validateSize && needsArrayHeader)
                    {
                        _ = sb.AppendLine($"if (isIndefiniteArray && (reader.Buffer.Length == 0 || reader.Buffer[0] == 0xFF)) {arityFailure}");
                    }
                    _ = sb.AppendLine($"int _s{i} = data.Length - reader.Buffer.Length;");
                    if (i == 0 && readsIndex) { _ = sb.AppendLine($"{property.PropertyTypeFullName} _index;"); }
                    if (property.PlutusKind is { } plutusKind)
                    {
                        // A byte string or list inside Plutus data takes no tag; a field that can be null is CHCB012, so only this branch needs it.
                        _ = sb.AppendLine(PlutusTagGuard($"{metadata.FullyQualifiedName}.{property.PropertyName}", plutusKind));
                    }
                    _ = sb.AppendLine(skipField);
                    if (i == 0 && readsIndex) { _ = EmitIndexCheck(sb, metadata, static _ => "_index", "_s0"); }
                }
            }

            // Capture end of last field before any break byte
            _ = sb.AppendLine("int _lastFieldEnd = data.Length - reader.Buffer.Length;");

            if (needsArrayHeader) { _ = EmitBreak(sb, "isIndefiniteArray", metadata.FullyQualifiedName, "array"); }
            if (constrIndex.HasValue) { _ = sb.AppendLine($"if (_indefiniteEnvelope) CborUnionWire.ReadEnvelopeEnd(ref reader, data, \"{metadata.FullyQualifiedName}\");"); }

            // Calculate bytesConsumed and build result
            _ = sb.AppendLine("bytesConsumed = data.Length - reader.Buffer.Length;");
            _ = EmitLazyResultStart(sb, metadata);
            _ = sb.AppendLine("_raw = data[..bytesConsumed],");

            for (int i = 0; i < fieldCount; i++)
            {
                string end = (i < fieldCount - 1) ? $"_s{i + 1}" : "_lastFieldEnd";
                _ = sb.AppendLine($"_field{i} = data[_s{i}..{end}],");
            }

            if (needsArrayHeader)
            {
                _ = sb.AppendLine("_isIndefinite = isIndefiniteArray,");
            }

            if (constrIndex is < 0)
            {
                _ = sb.AppendLine("_constrIndex = constrIndex,");
            }

            _ = EmitLazyResultEnd(sb, metadata);

            return sb;
        }

        // The result of a lazy reader: returned at once, or, when the type has a validator, kept in `result` until the validator passes.
        private static StringBuilder EmitLazyResultStart(StringBuilder sb, SerializableTypeMetadata metadata) => sb
            .AppendLine(metadata.Validator is null ? $"return new {metadata.FullyQualifiedName}" : $"{metadata.FullyQualifiedName} result = new()")
            .AppendLine("{");

        private static StringBuilder EmitLazyResultEnd(StringBuilder sb, SerializableTypeMetadata metadata) => metadata.Validator is null
            ? sb.AppendLine("};")
            : EmitSerializableTypeValidatorReader(sb.AppendLine("};"), metadata, "result").AppendLine("return result;");

        public static StringBuilder EmitLazyContainerReader(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            bool hasTag = metadata.CborTag.HasValue;

            // Read optional semantic tag
            if (hasTag)
            {
                _ = EmitTagReader(sb, metadata.CborTag, metadata.FullyQualifiedName);
            }

            // For single-primitive containers, validate CBOR major type so union try-catch can discriminate
            string? taggedScalarKind = null;
            string? taggedScalarPath = null;
            if (metadata.Properties.Count == 1)
            {
                SerializablePropertyMetadata prop = metadata.Properties[0];
                taggedScalarKind = prop.PropertyType.Replace("?", "") switch
                {
                    "string" => "text string",
                    "byte[]" => "byte string",
                    _ => null
                };
                string shapeBuffer = taggedScalarKind is not null ? "_shapeBuffer" : "reader.Buffer";
                string? guard = GetCborMajorTypeGuard(prop, metadata.FullyQualifiedName, shapeBuffer);
                if (guard is not null)
                {
                    if (taggedScalarKind is not null)
                    {
                        taggedScalarPath = $"{metadata.FullyQualifiedName}.{prop.PropertyName}";
                        _ = EmitContentBuffer(sb, "reader", shapeBuffer);
                    }
                    _ = sb.AppendLine(guard);
                }
                else
                {
                    // A break is no value, though SkipDataItem takes one where no array or map is open.
                    _ = sb.AppendLine($"if (!reader.Buffer.IsEmpty && reader.Buffer[0] == 0xFF) throw CborError.Decode(data, data.Length - reader.Buffer.Length, \"{metadata.FullyQualifiedName}.{prop.PropertyName}\", \"valid CBOR data item\", \"unexpected break\");");
                }
            }

            // PlutusBoundedBytes is a byte string inside Plutus data, which takes no tag.
            if (NormalizeTypeName(metadata.FullyQualifiedName) == "Chrysalis.Codec.Types.Cardano.Core.Common.PlutusBoundedBytes")
            {
                _ = sb.AppendLine(PlutusTagGuard($"{metadata.FullyQualifiedName}.{metadata.Properties[0].PropertyName}", "byte string"));
            }

            // For a container, the single field IS the entire CBOR data item (no array wrapper)
            _ = sb.AppendLine("int _s0 = data.Length - reader.Buffer.Length;");
            if (taggedScalarPath is not null)
            {
                // The shape guard used to reject tagged scalars with a typed error. Preserve that
                // contract if the newly accepted header's content is invalid, without wrapping untagged scans.
                _ = sb.AppendLine("try");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine("reader.SkipDataItem();");
                _ = sb.AppendLine("}");
                _ = sb.AppendLine("catch (global::SAIB.Cbor.CborException error) when ((data.Span[_s0] >> 5) == 6)");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"throw CborError.Reader(error, data, reader.Buffer.Length, _s0, false, \"{taggedScalarPath}\", \"{taggedScalarKind}\");");
                _ = sb.AppendLine("}");
            }
            else
            {
                _ = sb.AppendLine("reader.SkipDataItem();");
            }

            // Calculate bytesConsumed and build result
            _ = sb.AppendLine("bytesConsumed = data.Length - reader.Buffer.Length;");
            _ = EmitLazyResultStart(sb, metadata);
            _ = sb.AppendLine("_raw = data[..bytesConsumed],");
            _ = sb.AppendLine("_field0 = data[_s0..bytesConsumed],");
            _ = EmitLazyResultEnd(sb, metadata);

            return sb;
        }

        /// <summary>
        /// Emits a lazy Read() for CborMap record struct types.
        /// Scans field boundaries with SkipDataItem(), stores slices in _fieldN.
        /// </summary>
        public static StringBuilder EmitLazyMapReader(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            bool hasTag = metadata.CborTag.HasValue;
            bool isIntKey = IsIntKeyed(metadata);
            int fieldCount = metadata.Properties.Count;

            // Read optional semantic tag
            if (hasTag)
            {
                _ = EmitTagReader(sb, metadata.CborTag, metadata.FullyQualifiedName);
            }

            // Read map header
            _ = sb.AppendLine("reader.ReadBeginMap();");
            _ = sb.AppendLine("int mapSize = reader.ReadSize();");
            _ = sb.AppendLine("bool isIndefiniteMap = mapSize == -1;");
            _ = sb.AppendLine("int mapRemaining = mapSize;");

            // Declare slice variables for each property
            for (int i = 0; i < fieldCount; i++)
            {
                _ = sb.AppendLine($"ReadOnlyMemory<byte> _sf{i} = default;");
            }

            // Track only unrecognized keys separately; known fields already have distinct slice slots.
            _ = sb.AppendLine($"HashSet<{(isIntKey ? "int" : "string")}>? unknownKeys = null;");

            // Loop through map entries
            _ = sb.AppendLine("while (isIndefiniteMap ? (reader.Buffer.Length > 0 && reader.Buffer[0] != 0xFF) : mapRemaining > 0)");
            _ = sb.AppendLine("{");

            // Read key
            _ = sb.AppendLine("int keyOffset = data.Length - reader.Buffer.Length;");
            _ = isIntKey
                ? sb.AppendLine("int key = reader.ReadInt32();")
                : sb.AppendLine("string key = reader.ReadString();");

            // Mark value start, skip value, mark value end
            _ = sb.AppendLine("int _vs = data.Length - reader.Buffer.Length;");
            // A break is no value, though SkipDataItem takes one where no array or map is open.
            _ = sb.AppendLine($"if (!reader.Buffer.IsEmpty && reader.Buffer[0] == 0xFF) throw CborError.Decode(data, _vs, \"{metadata.FullyQualifiedName}\", \"valid CBOR data item\", \"unexpected break\");");
            _ = sb.AppendLine("reader.SkipDataItem();");
            _ = sb.AppendLine("int _ve = data.Length - reader.Buffer.Length;");

            // Switch on key to store slice in corresponding field
            _ = sb.AppendLine("switch (key)");
            _ = sb.AppendLine("{");
            for (int i = 0; i < fieldCount; i++)
            {
                SerializablePropertyMetadata prop = metadata.Properties[i];
                string keyLiteral = isIntKey
                    ? prop.PropertyKeyInt?.ToString(System.Globalization.CultureInfo.InvariantCulture)!
                    : $"\"{EscapeStringLiteral(prop.PropertyKeyString ?? "")}\"";
                _ = sb.AppendLine($"case {keyLiteral}:");
                _ = sb.AppendLine($"if (!_sf{i}.IsEmpty) throw CborError.Decode(data, keyOffset, \"{metadata.FullyQualifiedName}\", \"unique field key\", key);");
                _ = sb.AppendLine($"_sf{i} = data[_vs.._ve];");
                _ = sb.AppendLine("break;");
            }
            _ = sb.AppendLine("default:");
            _ = sb.AppendLine($"if (!(unknownKeys ??= new()).Add(key)) throw CborError.Decode(data, keyOffset, \"{metadata.FullyQualifiedName}\", \"unique field key\", key);");
            _ = sb.AppendLine("break;");
            _ = sb.AppendLine("}");

            _ = sb.AppendLine("if (mapSize > 0) mapRemaining--;");
            _ = sb.AppendLine("}");

            // Handle indefinite break byte
            _ = EmitBreak(sb, "isIndefiniteMap", metadata.FullyQualifiedName, "map");

            // A required key that never arrived is refused here, as the eager reader refuses it, not at the first getter.
            for (int i = 0; i < fieldCount; i++)
            {
                SerializablePropertyMetadata prop = metadata.Properties[i];
                if (prop.IsRequired)
                {
                    _ = sb.AppendLine($"if (_sf{i}.IsEmpty) throw CborError.Decode(data, data.Length - reader.Buffer.Length, \"{metadata.FullyQualifiedName}.{prop.PropertyName}\", \"required field\", \"missing\");");
                }
            }

            // Calculate bytesConsumed and build result
            _ = sb.AppendLine("bytesConsumed = data.Length - reader.Buffer.Length;");
            _ = EmitLazyResultStart(sb, metadata);
            _ = sb.AppendLine("_raw = data[..bytesConsumed],");

            for (int i = 0; i < fieldCount; i++)
            {
                _ = sb.AppendLine($"_field{i} = _sf{i},");
            }

            _ = sb.AppendLine("_isIndefinite = isIndefiniteMap,");
            _ = EmitLazyResultEnd(sb, metadata);

            return sb;
        }

        public static StringBuilder EmitSerializablePropertyReader(StringBuilder sb, SerializablePropertyMetadata metadata, string propertyName, string typePath, bool isList = false, bool trackFields = false, int fieldIndex = -1, string? parentRemainingVar = null, bool useFieldMask = false)
        {
            _ = sb.AppendLine($"{metadata.PropertyTypeFullName} {propertyName} = default{(metadata.PropertyType.Contains("?") ? "" : "!")};");

            if (isList && parentRemainingVar is not null)
            {
                _ = sb.AppendLine($"if ({parentRemainingVar} > 0 || ({parentRemainingVar} < 0 && !reader.Buffer.IsEmpty && reader.Buffer[0] != 0xFF))");
                _ = sb.AppendLine("{");

                if (trackFields && fieldIndex >= 0)
                {
                    _ = sb.AppendLine(useFieldMask ? $"fieldsRead |= 1UL << {fieldIndex};" : $"fieldsRead[{fieldIndex}] = true;");
                }
            }

            if (metadata.IsNullable || metadata.IsTypeNullable)
            {
                bool isValueTypeMemory = !metadata.IsTypeNullable && IsReadOnlyMemoryByteType(metadata.PropertyTypeFullName);
                string nullAssignment = (isValueTypeMemory || metadata.IsOpenGeneric) ? "default" : "null";
                _ = sb.AppendLine($"if (reader.Buffer.Length > 0 && (reader.Buffer[0] == 0xF6 || reader.Buffer[0] == 0xF7))");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"reader.SkipDataItem();");
                _ = sb.AppendLine($"{propertyName} = {nullAssignment};");
                _ = sb.AppendLine("}");
                _ = sb.AppendLine($"else");
                _ = sb.AppendLine("{");
            }

            string errorStart = $"_errorStart{propertyName}";
            string errorSlice = $"_errorSlice{propertyName}";
            string fieldPath = $"{typePath}.{metadata.PropertyName}";
            string fieldType = $"typeof({metadata.TypeofType})";
            string? errorSlot = null;
            string expectedType = fieldType;
            if (metadata.IsList && !metadata.IsListItemTypeOpenGeneric)
            {
                errorSlot = $"_errorSlot{propertyName}";
                expectedType = $"({errorSlot} == 1 ? typeof({StripOuterNullability(metadata.ListItemTypeFullName!).Replace("?", "")}) : {fieldType})";
            }
            else if (metadata.IsMap && (!metadata.IsMapKeyTypeOpenGeneric || !metadata.IsMapValueTypeOpenGeneric))
            {
                errorSlot = $"_errorSlot{propertyName}";
                string keyType = metadata.IsMapKeyTypeOpenGeneric ? fieldType : $"typeof({StripOuterNullability(metadata.MapKeyTypeFullName!).Replace("?", "")})";
                string valueType = metadata.IsMapValueTypeOpenGeneric ? fieldType : $"typeof({StripOuterNullability(metadata.MapValueTypeFullName!).Replace("?", "")})";
                expectedType = $"({errorSlot} switch {{ 1 => {keyType}, 2 => {valueType}, _ => {fieldType} }})";
            }
            if (metadata.PlutusKind is { } plutusKind)
            {
                _ = sb.AppendLine(PlutusTagGuard(fieldPath, plutusKind));
            }
            _ = sb.AppendLine($"int {errorStart} = data.Length - reader.Buffer.Length;");
            _ = sb.AppendLine($"bool {errorSlice} = false;");
            if (errorSlot is not null)
            {
                _ = sb.AppendLine($"int {errorSlot} = 0;");
            }
            _ = sb.AppendLine("try");
            _ = sb.AppendLine("{");
            _ = EmitPrimitiveOrObjectReader(sb, metadata, propertyName, fieldPath, errorStart, errorSlice, errorSlot);
            _ = sb.AppendLine("}");
            string context = $"error, data, reader.Buffer.Length, {errorStart}, {errorSlice}, \"{fieldPath}\"";
            _ = sb.AppendLine($"catch (Exception error) when (CborError.ShouldWrapReader(error, {errorStart}, \"{fieldPath}\"))");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine($"throw CborError.Reader({context}, CborError.Expected({expectedType}));");
            _ = sb.AppendLine("}");

            if (metadata.IsNullable || metadata.IsTypeNullable)
            {
                _ = sb.AppendLine("}");
            }

            if (isList && parentRemainingVar is not null)
            {
                _ = sb.AppendLine($"if ({parentRemainingVar} > 0) {parentRemainingVar}--;");
                _ = sb.AppendLine("}");
            }

            _ = sb.AppendLine();

            return sb;
        }

        public static StringBuilder EmitPrimitivePropertyReader(StringBuilder sb, string type, string propertyName, string? typePath = null) =>
            EmitPrimitiveRead(sb, type.Replace("?", ""), PropertySite(propertyName, typePath));

        // Where one primitive read lands in the generated code: the reader and the bytes behind it, the text
        // around the value that is read, and the variable a value read in several statements goes into.
        // Place names the item in an error. Declare says the variable is declared first and After says what
        // takes it then. Mark gives a CborAny read and an element read their own variable names in a shared
        // scope. Located says the site reports the position and path of a data item that does not read.
        private sealed record PrimitiveSite(
            string Reader,
            string Data,
            string Open,
            string Close,
            string Place = "",
            string Target = "",
            bool Declare = false,
            string? After = null,
            string? Mark = null,
            bool Located = false);

        // The site of a value that is read into a variable that exists, in the generated Read.
        private static PrimitiveSite PropertySite(string name, string? typePath = null) =>
            new("reader", "data", $"{name} = ", ";", typePath ?? name, name, Located: true);

        // The one switch that gives the read of a primitive type, for a list item, a map key or value
        // and a property alike. A type that is not primitive adds nothing.
        private static StringBuilder EmitPrimitiveRead(StringBuilder sb, string type, PrimitiveSite site)
        {
            (PrimitiveFamily family, string method) = GetPrimitiveReader(type);
            bool encoded = family == PrimitiveFamily.EncodedValue;
            switch (family)
            {
                case PrimitiveFamily.None:
                default:
                    break;
                case PrimitiveFamily.Scalar:
                    _ = sb.AppendLine($"{site.Open}{site.Reader}.{method}(){site.Close}");
                    break;
                case PrimitiveFamily.UInt16:
                    _ = sb.AppendLine($"{site.Open}CborPrimitiveReaders.ReadUInt16(ref {site.Reader}, {site.Data}, \"{site.Place}\"){site.Close}");
                    break;
                case PrimitiveFamily.ByteMemory:
                case PrimitiveFamily.EncodedValue:
                    if (site.Declare)
                    {
                        _ = sb.AppendLine($"{(encoded ? CborEncodeValueFullName : "global::System.ReadOnlyMemory<byte>")} {site.Target};");
                    }
                    _ = EmitByteMemoryRead(sb, site.Reader, site.Data, $"{site.Target} =", encoded, site.Place);
                    if (site.After is not null)
                    {
                        _ = sb.AppendLine(site.After);
                    }
                    break;
                case PrimitiveFamily.Any:
                    _ = EmitCborAnyRead(sb, site);
                    break;
                case PrimitiveFamily.Label:
                    _ = EmitCborLabelRead(sb, site);
                    break;
            }

            return sb;
        }

        // The one read of a list item, a map key or a map value, for the eager reader and the lazy getters
        // alike. A primitive type reads as EmitPrimitiveRead says; an open generic type reads through
        // GenericSerializationUtil and any other type through its own Read; the reader then goes on after
        // the bytes that were consumed. A site that declares its variable reads without a block, the others
        // read into a variable that exists, in a block. A site's Mark names the position and count variables.
        private static StringBuilder EmitElementRead(StringBuilder sb, string type, bool openGeneric, PrimitiveSite site)
        {
            string cleanType = StripOuterNullability(type);
            if (!openGeneric && IsPrimitiveType(cleanType))
            {
                return EmitPrimitiveRead(sb, cleanType, site);
            }

            string pos = site.Mark is null ? "_pos" : $"_{site.Mark}Pos";
            string consumed = site.Mark is null ? "_consumed" : $"_{site.Mark}Consumed";
            string assign = site.Declare ? $"var {site.Target} = " : site.Open;
            string slice = $"{site.Data}.Slice({pos})";
            string read = openGeneric
                ? $"{GenericSerializationUtilFullname}.ReadAnyWithConsumed<{type}>({slice}, out int {consumed})"
                : $"({type}){cleanType}.Read({slice}, out int {consumed})";
            if (!site.Declare)
            {
                _ = sb.AppendLine("{");
            }
            _ = sb.AppendLine($"int {pos} = {site.Data}.Length - {site.Reader}.Buffer.Length;");
            _ = sb.AppendLine($"{assign}{read};");
            _ = sb.AppendLine($"{site.Reader} = new CborReader({site.Data}.Span.Slice({pos} + {consumed}));");
            if (site.After is not null)
            {
                _ = sb.AppendLine(site.After);
            }
            if (!site.Declare)
            {
                _ = sb.AppendLine("}");
            }

            return sb;
        }

        // The rule of [CborIndefinite] and [CborDefinite] on a list or a map property, for the eager reader and
        // the lazy getters alike: a property marked indefinite refuses a definite header, one marked definite
        // refuses an indefinite header, and an unmarked property adds nothing. The conditions are the reader's
        // own text for each form; the error is placed at the offset in the data.
        private static StringBuilder EmitFormRule(StringBuilder sb, SerializablePropertyMetadata prop, string isDefinite, string isIndefinite, string data, string offset, string typePath, string kind)
        {
            if (prop.IsIndefinite)
            {
                _ = sb.AppendLine($"if ({isDefinite})");
                _ = sb.AppendLine($"    throw CborError.Decode({data}, {offset}, \"{typePath}\", \"indefinite {kind}\", \"definite {kind}\");");
            }
            else if (prop.IsDefinite)
            {
                _ = sb.AppendLine($"if ({isIndefinite})");
                _ = sb.AppendLine($"    throw CborError.Decode({data}, {offset}, \"{typePath}\", \"definite {kind}\", \"indefinite {kind}\");");
            }

            return sb;
        }

        private static StringBuilder EmitCborAnyRead(StringBuilder sb, PrimitiveSite site)
        {
            string pos = site.Mark is null ? "_pos" : $"_{site.Mark}Pos";
            string end = site.Mark is null ? "_end" : $"_{site.Mark}End";
            if (site.Mark is null)
            {
                _ = sb.AppendLine("{");
            }
            _ = sb.AppendLine($"int {pos} = {site.Data}.Length - {site.Reader}.Buffer.Length;");
            if (site.Located)
            {
                _ = sb.AppendLine($"if (!{site.Reader}.Buffer.IsEmpty && {site.Reader}.Buffer[0] == 0xFF) throw CborError.Decode({site.Data}, {pos}, \"{site.Place}\", \"valid CBOR data item\", \"unexpected break\");");
            }
            _ = sb.AppendLine($"{site.Reader}.ReadDataItem();");
            _ = sb.AppendLine($"int {end} = {site.Data}.Length - {site.Reader}.Buffer.Length;");
            _ = sb.AppendLine($"{site.Open}new global::Chrysalis.Codec.Types.CborAny({site.Data}[{pos}..{end}]){site.Close}");
            if (site.Mark is null)
            {
                _ = sb.AppendLine("}");
            }

            return sb;
        }

        private static StringBuilder EmitCborLabelRead(StringBuilder sb, PrimitiveSite site)
        {
            string failure = site.Located
                ? $"{site.Data}, {site.Data}.Length - {site.Reader}.Buffer.Length, \"{site.Place}\""
                : $"{site.Data}, 0, \"CborLabel\"";
            _ = sb.AppendLine($"{site.Open}{site.Reader}.GetCurrentDataItemType() switch");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine($"    CborDataItemType.Unsigned or CborDataItemType.Signed => new global::Chrysalis.Codec.Types.CborLabel({site.Reader}.ReadInt64()),");
            _ = sb.AppendLine($"    CborDataItemType.String => new global::Chrysalis.Codec.Types.CborLabel({site.Reader}.ReadString()),");
            _ = sb.AppendLine($"    _ => throw CborError.Decode({failure}, \"integer or text string\")");
            _ = sb.AppendLine($"}}{site.Close}");

            return sb;
        }

        // A failed TryReadSemanticTag can cache the non-tag header and move Buffer past it.
        private static string HasTag(string buffer) => $"!{buffer}.IsEmpty && ({buffer}[0] >> 5) == 6";

        // A byte string or list inside Plutus data takes no tag: C2 41 AA is an integer, not the bytes AA, and D87A 80 is a constructor, not a list. The error is placed at the tag.
        private static string PlutusTagGuard(string typePath, string kind) =>
            $"if ({HasTag("reader.Buffer")}) throw CborError.Decode(data, data.Length - reader.Buffer.Length, \"{typePath}\", \"{kind}\");";

        private static StringBuilder EmitContentBuffer(StringBuilder sb, string reader, string buffer)
        {
            _ = sb.AppendLine($"var {buffer} = {reader}.Buffer;");
            _ = sb.AppendLine($"if ({HasTag(buffer)})");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine($"var _tagProbe = {reader};");
            _ = sb.AppendLine("try");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine("_ = _tagProbe.TryReadSemanticTag(out _);");
            _ = sb.AppendLine($"{buffer} = _tagProbe.Buffer;");
            _ = sb.AppendLine("}");
            _ = sb.AppendLine("catch (global::SAIB.Cbor.CborException)");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine("// Leave malformed tag prefixes to the real reader or the original shape guard.");
            _ = sb.AppendLine("}");
            _ = sb.AppendLine("}");
            return sb;
        }

        // An encoded value (CborEncodedValue) takes tag 24 once, or no tag; place names it in an error.
        private static StringBuilder EmitByteMemoryRead(StringBuilder sb, string reader, string data, string assignment, bool encoded = false, string place = "")
        {
            string Wrap(string memory) => encoded ? $"new {CborEncodeValueFullName}({memory})" : memory;
            _ = sb.AppendLine("{");
            if (encoded)
            {
                // The tag is read here, so SAIB, which skips one tag, would skip a second: that one is refused too.
                _ = sb.AppendLine($"if ({HasTag($"{reader}.Buffer")})");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"int _encodedTagStart = {data}.Length - {reader}.Buffer.Length;");
                _ = sb.AppendLine($"_ = {reader}.TryReadSemanticTag(out ulong _encodedTag);");
                _ = sb.AppendLine($"if (_encodedTag != 24) throw CborError.Decode({data}, _encodedTagStart, \"{place}\", \"tag 24\", _encodedTag);");
                _ = sb.AppendLine($"if ({HasTag($"{reader}.Buffer")}) throw CborError.Decode({data}, {data}.Length - {reader}.Buffer.Length, \"{place}\", \"byte string\");");
                _ = sb.AppendLine("}");
            }
            // Probe on a copy: don't extend the set of tag prefixes the real reader accepts. An encoded value has no tag left here.
            _ = encoded ? sb.AppendLine($"var _content = {reader}.Buffer;") : EmitContentBuffer(sb, reader, "_content");
            _ = sb.AppendLine("if (!_content.IsEmpty && _content[0] == 0x5F)");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine($"{assignment} {Wrap($"(ReadOnlyMemory<byte>){reader}.ReadByteStringToArray()")};");
            _ = sb.AppendLine("}");
            _ = sb.AppendLine("else");
            _ = sb.AppendLine("{");
            _ = sb.AppendLine($"ReadOnlySpan<byte> _bs = {reader}.ReadByteString();");
            _ = sb.AppendLine($"int _after = {data}.Length - {reader}.Buffer.Length;");
            _ = sb.AppendLine($"{assignment} {Wrap($"{data}.Slice(_after - _bs.Length, _bs.Length)")};");
            _ = sb.AppendLine("}");
            _ = sb.AppendLine("}");
            return sb;
        }

        public static StringBuilder EmitObjectPropertyReader(StringBuilder sb, SerializablePropertyMetadata metadata, string propertyName, string typePath, string errorStart, string errorSlice, string? errorSlot)
        {
            if (metadata.IsList)
            {
                if (metadata.ListItemTypeFullName is null || metadata.ListItemType is null)
                {
                    throw new InvalidOperationException($"List item type is null for property {metadata.PropertyName}");
                }

                _ = sb.AppendLine($"{metadata.ListItemTypeFullName} {propertyName}TempItem = default;");
                _ = sb.AppendLine($"reader.ReadBeginArray();");
                _ = sb.AppendLine($"int {propertyName}ArraySize = reader.ReadSize();");
                _ = sb.AppendLine($"bool {propertyName}IsIndefinite = {propertyName}ArraySize == -1;");

                _ = EmitFormRule(sb, metadata, $"!{propertyName}IsIndefinite", $"{propertyName}IsIndefinite", "data", errorStart, typePath, "array");
                _ = sb.AppendLine($"List<{metadata.ListItemTypeFullName}> {propertyName}TempList = new({ClampedCapacity($"{propertyName}ArraySize")});");
                _ = sb.AppendLine($"int {propertyName}ArrayRemaining = {propertyName}ArraySize;");
                _ = sb.AppendLine($"while ({propertyName}IsIndefinite ? (reader.Buffer.Length > 0 && reader.Buffer[0] != 0xFF) : {propertyName}ArrayRemaining > 0)");
                _ = sb.AppendLine("{");

                _ = sb.AppendLine($"{errorStart} = data.Length - reader.Buffer.Length;");
                bool slicedListItemTypeFullName = metadata.IsListItemTypeOpenGeneric || !IsPrimitiveType(metadata.ListItemTypeFullName);
                _ = sb.AppendLine($"{errorSlice} = {(slicedListItemTypeFullName ? "true" : "false")};");
                if (errorSlot is not null)
                {
                    _ = sb.AppendLine($"{errorSlot} = 1;");
                }
                _ = EmitElementRead(sb, metadata.ListItemTypeFullName, metadata.IsListItemTypeOpenGeneric, PropertySite($"{propertyName}TempItem", typePath));

                _ = sb.AppendLine($"{propertyName}TempList.Add({propertyName}TempItem);");
                _ = sb.AppendLine($"if ({propertyName}ArraySize > 0) {propertyName}ArrayRemaining--;");

                _ = sb.AppendLine("}");
                _ = EmitBreak(sb, $"{propertyName}IsIndefinite", typePath, "array");
                _ = sb.AppendLine($"{propertyName} = {ListAsMember(metadata, $"{propertyName}TempList")};");
                _ = sb.AppendLine($"if ({propertyName}IsIndefinite)");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"    global::Chrysalis.Codec.Serialization.IndefiniteStateTracker.SetIndefinite({propertyName});");
                _ = sb.AppendLine("}");

                return sb;
            }

            if (metadata.IsMap)
            {
                if (metadata.MapKeyTypeFullName is null || metadata.MapValueTypeFullName is null)
                {
                    throw new InvalidOperationException($"Map key or value type is null for property {metadata.PropertyName}");
                }

                _ = sb.AppendLine($"{metadata.MapKeyTypeFullName} {propertyName}TempKeyItem = default;");
                _ = sb.AppendLine($"{metadata.MapValueTypeFullName} {propertyName}TempValueItem = default;");
                _ = sb.AppendLine($"reader.ReadBeginMap();");
                _ = sb.AppendLine($"int {propertyName}MapSize = reader.ReadSize();");
                _ = sb.AppendLine($"bool {propertyName}MapIsIndefinite = {propertyName}MapSize == -1;");

                _ = EmitFormRule(sb, metadata, $"!{propertyName}MapIsIndefinite", $"{propertyName}MapIsIndefinite", "data", errorStart, typePath, "map");
                _ = sb.AppendLine($"var {propertyName}TempMap = {MapInitializer(metadata, typePath, ClampedCapacity($"{propertyName}MapSize"))};");
                _ = sb.AppendLine($"int {propertyName}MapRemaining = {propertyName}MapSize;");
                _ = sb.AppendLine($"while ({propertyName}MapIsIndefinite ? (reader.Buffer.Length > 0 && reader.Buffer[0] != 0xFF) : {propertyName}MapRemaining > 0)");
                _ = sb.AppendLine("{");

                _ = sb.AppendLine($"{errorStart} = data.Length - reader.Buffer.Length;");
                bool slicedMapKeyTypeFullName = metadata.IsMapKeyTypeOpenGeneric || !IsPrimitiveType(metadata.MapKeyTypeFullName);
                _ = sb.AppendLine($"{errorSlice} = {(slicedMapKeyTypeFullName ? "true" : "false")};");
                if (errorSlot is not null)
                {
                    _ = sb.AppendLine($"{errorSlot} = 1;");
                }
                _ = EmitElementRead(sb, metadata.MapKeyTypeFullName, metadata.IsMapKeyTypeOpenGeneric, PropertySite($"{propertyName}TempKeyItem", typePath));

                _ = sb.AppendLine($"{errorStart} = data.Length - reader.Buffer.Length;");
                bool slicedMapValueTypeFullName = metadata.IsMapValueTypeOpenGeneric || !IsPrimitiveType(metadata.MapValueTypeFullName);
                _ = sb.AppendLine($"{errorSlice} = {(slicedMapValueTypeFullName ? "true" : "false")};");
                if (errorSlot is not null)
                {
                    _ = sb.AppendLine($"{errorSlot} = 2;");
                }
                _ = EmitElementRead(sb, metadata.MapValueTypeFullName, metadata.IsMapValueTypeOpenGeneric, PropertySite($"{propertyName}TempValueItem", typePath));

                if (metadata.IsPairList)
                {
                    _ = sb.AppendLine($"{propertyName}TempMap.Add(new({propertyName}TempKeyItem, {propertyName}TempValueItem));");
                }
                else if (IsLedgerMap(typePath))
                {
                    _ = sb.AppendLine($"{propertyName}TempMap[{propertyName}TempKeyItem] = {propertyName}TempValueItem;");
                }
                else
                {
                    _ = sb.AppendLine($"_ = {propertyName}TempMap.TryAdd({propertyName}TempKeyItem, {propertyName}TempValueItem);");
                }
                _ = sb.AppendLine($"if ({propertyName}MapSize > 0) {propertyName}MapRemaining--;");

                _ = sb.AppendLine("}");
                _ = EmitBreak(sb, $"{propertyName}MapIsIndefinite", typePath, "map");
                _ = sb.AppendLine($"{propertyName} = {propertyName}TempMap;");
                _ = sb.AppendLine($"if ({propertyName}MapIsIndefinite)");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"    global::Chrysalis.Codec.Serialization.IndefiniteStateTracker.SetIndefinite({propertyName});");
                _ = sb.AppendLine("}");

                return sb;
            }

            _ = sb.AppendLine($"{errorSlice} = true;");
            if (metadata.IsOpenGeneric)
            {
                _ = EmitGenericWithTypeParamsReader(sb, metadata.PropertyTypeFullName, propertyName);
            }
            else if (metadata.UnionHints.Count > 0 && metadata.UnionHintDiscriminantProperty is not null)
            {
                _ = EmitUnionHintReader(sb, metadata, propertyName);
            }
            else
            {
                string callType = metadata.NonNullableTypeFullName;
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"int _pos = data.Length - reader.Buffer.Length;");
                _ = sb.AppendLine($"{propertyName} = ({metadata.PropertyTypeFullName}){callType}.Read(data.Slice(_pos), out int _consumed);");
                _ = sb.AppendLine($"reader = new CborReader(data.Span.Slice(_pos + _consumed));");
                _ = sb.AppendLine("}");
            }
            return sb;
        }

        public static StringBuilder EmitUnionHintReader(StringBuilder sb, SerializablePropertyMetadata metadata, string propertyName)
        {
            string discriminantProp = metadata.UnionHintDiscriminantProperty!;
            string suffix = ToLocalPart(metadata.PropertyName);
            string prefix = propertyName.EndsWith(suffix, StringComparison.Ordinal)
                ? propertyName.Substring(0, propertyName.Length - suffix.Length)
                : propertyName;
            string discriminantVar = $"{prefix}{ToLocalPart(discriminantProp)}";

            _ = sb.AppendLine("{");
            _ = sb.AppendLine($"int _pos = data.Length - reader.Buffer.Length;");
            _ = sb.AppendLine($"int _consumed;");
            if (Enumerable.Range(0, metadata.UnionHints.Count).Any(index => HintLazyCase(metadata, index) > 0))
            {
                _ = sb.AppendLine("{ CborReader _skip = new(data.Span.Slice(_pos)); _skip.SkipDataItem(); _consumed = data.Length - _pos - _skip.Buffer.Length; }");
            }
            _ = sb.AppendLine($"{propertyName} = {discriminantVar} switch");
            _ = sb.AppendLine("{");
            int slot = 0;
            foreach (KeyValuePair<int, string> hint in metadata.UnionHints)
            {
                int lazyCase = HintLazyCase(metadata, slot++);
                _ = sb.AppendLine(lazyCase > 0 ? $"    {hint.Key} => new {metadata.NonNullableTypeFullName}((byte){lazyCase}, data.Slice(_pos, _consumed)),"
                    : $"    {hint.Key} => ({metadata.PropertyTypeFullName}){hint.Value}.Read(data.Slice(_pos), out _consumed),");
            }
            _ = sb.AppendLine($"    _ => ({metadata.PropertyTypeFullName}){metadata.NonNullableTypeFullName}.Read(data.Slice(_pos), out _consumed)");
            _ = sb.AppendLine("};");
            _ = sb.AppendLine($"reader = new CborReader(data.Span.Slice(_pos + _consumed));");
            _ = sb.AppendLine("}");
            return sb;
        }

        /// <summary>
        /// Returns a guard statement that validates the CBOR major type for a primitive property,
        /// or null if no guard is needed.
        /// </summary>
        private static string? GetCborMajorTypeGuard(SerializablePropertyMetadata prop, string owningType, string buffer)
        {
            string cleanType = prop.PropertyType.Replace("?", "");
            string fullType = prop.NonNullableTypeFullName;
            (string? condition, string? kind) = cleanType switch
            {
                "int" or "long" => ($"({buffer}[0] >> 5) is not (0 or 1)", "integer"),
                "uint" or "ushort" or "ulong" => ($"({buffer}[0] >> 5) != 0", "unsigned integer"),
                "string" => ($"({buffer}[0] >> 5) != 3", "text string"),
                "bool" => ($"{buffer}[0] is not (0xF4 or 0xF5)", "boolean"),
                "float" => ($"{buffer}[0] != 0xFA", "floating point"),
                "double" => ($"{buffer}[0] != 0xFB", "floating point"),
                "byte[]" => ($"({buffer}[0] >> 5) != 2", "byte string"),
                _ when prop.CborMap is not null => ($"({buffer}[0] >> 5) != 5", "map"),
                _ when prop.IsPairList => ($"({buffer}[0] >> 5) != 5", "map"),
                _ when cleanType.Contains("Dictionary<") => ($"({buffer}[0] >> 5) != 5", KnownCollectionKind(fullType, "Dictionary", "map")),
                _ when cleanType.Contains("List<") =>
                    ($"({buffer}[0] >> 5) is not (4 or 6)", fullType.Contains("Chrysalis.Codec.Types.CborList<") ? "array" : KnownCollectionKind(fullType, "List", "array")),
                _ => (null, null)
            };
            string expected = kind is null ? $"typeof({prop.TypeofType})" : $"\"{kind}\"";
            if (condition is not null && (prop.IsNullable || prop.IsTypeNullable))
            {
                // A member that takes null lets its own null through, not one behind a tag, and its getter gives the null back.
                condition = $"(reader.Buffer[0] is not (0xF6 or 0xF7) && {condition})";
            }
            return condition is null
                ? null
                : $"if ({buffer}.IsEmpty || {condition}) throw CborError.Decode(data, data.Length - reader.Buffer.Length, \"{owningType}.{prop.PropertyName}\", {expected});";

            static string? KnownCollectionKind(string type, string definition, string kind) =>
                (type.StartsWith($"global::System.Collections.Generic.{definition}<", StringComparison.Ordinal)
                    || type.StartsWith($"System.Collections.Generic.{definition}<", StringComparison.Ordinal)) ? kind : null;
        }

        public static StringBuilder EmitCborReaderInstance(StringBuilder sb, string dataName)
        {
            _ = sb.AppendLine($"var reader = new CborReader({dataName}.Span);");
            return sb;
        }

        public static StringBuilder EmitConstrTagReader(StringBuilder sb, int? alternative, string typePath)
        {
            bool runtime = alternative is null or < 0;
            int tag = alternative is >= 0 and <= 127 ? ResolveTag(alternative.Value) : 102;
            _ = sb.AppendLine("int _constrIndexStart = data.Length - reader.Buffer.Length;");
            _ = sb.AppendLine("if (!reader.TryReadSemanticTag(out ulong _constrIndexRaw))");
            _ = sb.AppendLine(runtime
                ? $"    throw CborError.Decode(data, 0, \"{typePath}.constrIndex\", \"semantic tag\");"
                : $"    throw CborError.Decode(data, _constrIndexStart, \"{typePath}\", \"tag {tag}\");");
            _ = sb.AppendLine("bool _indefiniteEnvelope = false;");
            if (runtime)
            {
                _ = sb.AppendLine("int _compactIndex = CborUnionWire.CompactAlternative(_constrIndexRaw);");
                _ = sb.AppendLine("ulong constrIndex = _compactIndex < 0 ? 0UL : (ulong)_compactIndex;");
            }
            else
            {
                _ = sb.AppendLine($"ulong constrIndex = {alternative};");
            }

            _ = sb.AppendLine($"if (_constrIndexRaw == 102) {{ constrIndex = CborUnionWire.ReadAlternative(ref reader, data, \"{typePath}\", out _indefiniteEnvelope);");
            if (runtime) { return sb.AppendLine($"}} else if (_compactIndex < 0) throw CborError.Decode(data, _constrIndexStart, \"{typePath}\", \"Plutus constructor tag\", _constrIndexRaw);"); }
            _ = sb.AppendLine($"    if (constrIndex != {alternative}) throw CborError.Decode(data, _constrIndexStart, \"{typePath}\", \"constructor {alternative}\", constrIndex); }}");
            return sb.AppendLine($"else if (_constrIndexRaw != {tag}) throw CborError.DecodeTag(\"{typePath}\", \"tag {tag}\", _constrIndexRaw);");
        }

        public static StringBuilder EmitBreak(StringBuilder sb, string flag, string typePath, string kind) => sb.AppendLine(
            $"if ({flag}) {{ if (reader.Buffer.IsEmpty || reader.Buffer[0] != 0xFF) throw CborError.Decode(data, data.Length - reader.Buffer.Length, \"{typePath}\", \"end of indefinite {kind}\"); reader.ReadDataItem(); }}");

        private static void EmitTupleHeader(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            GetListArityBounds(metadata, out int min, out int max);
            string arity = min == max ? $"{max}" : $"{min}..{max}";
            _ = sb.AppendLine("int _arrayStart = data.Length - reader.Buffer.Length;");
            // Plutus data takes no tag between a constructor's tag, or the alternative of the tag-102 form, and its field list.
            if (metadata.SerializationType == SerializationType.Constr) { _ = sb.AppendLine(PlutusTagGuard(metadata.FullyQualifiedName, "array")); }
            _ = sb.AppendLine("reader.ReadBeginArray();");
            _ = sb.AppendLine("int arraySize = reader.ReadSize();");
            _ = sb.AppendLine("bool isIndefiniteArray = arraySize == -1;");
            _ = sb.AppendLine($"if (!isIndefiniteArray && (arraySize < {min} || arraySize > {max})) throw CborError.ArrayLength(data, _arrayStart, \"{metadata.FullyQualifiedName}\", \"array length {arity}\", arraySize);");
        }

        public static StringBuilder EmitTagReader(StringBuilder sb, int? tag, string typePath)
        {
            if (tag.HasValue)
            {
                if (tag.Value >= 0)
                {
                    _ = sb.AppendLine("int _tagIndexStart = data.Length - reader.Buffer.Length;");
                    _ = sb.AppendLine("if (!reader.TryReadSemanticTag(out ulong _tagIndexRaw))");
                    _ = sb.AppendLine($"    throw CborError.Decode(data, _tagIndexStart, \"{typePath}\", \"tag {tag}\");");
                    _ = sb.AppendLine($"if (_tagIndexRaw != {tag}) throw CborError.DecodeTag(\"{typePath}\", \"tag {tag}\", _tagIndexRaw);");
                }
                else
                {
                    _ = sb.AppendLine("if (!reader.TryReadSemanticTag(out ulong _tagIndexRaw))");
                    _ = sb.AppendLine($"    throw CborError.Decode(data, 0, \"{typePath}.tagIndex\", \"semantic tag\");");
                }
            }

            return sb;
        }

        public static StringBuilder EmitSerializableTypeValidatorReader(StringBuilder sb, SerializableTypeMetadata metadata, string propertyName)
        {
            if (metadata.Validator is not null)
            {
                _ = sb.AppendLine($"{metadata.Validator} validator = new();");
                _ = sb.AppendLine($"if (!validator.Validate({propertyName})) throw __CborValidationError(data.Length - reader.Buffer.Length);");
            }

            return sb;
        }

        public static StringBuilder EmitGenericWithTypeParamsReader(StringBuilder sb, string type, string propertyName)
        {
            _ = sb.AppendLine("{");
            _ = sb.AppendLine($"int _pos = data.Length - reader.Buffer.Length;");
            _ = sb.AppendLine($"{propertyName} = {GenericSerializationUtilFullname}.ReadAnyWithConsumed<{type}>(data.Slice(_pos), out int _consumed);");
            _ = sb.AppendLine($"reader = new CborReader(data.Span.Slice(_pos + _consumed));");
            _ = sb.AppendLine("}");
            return sb;
        }

        public static StringBuilder EmitMapValueReader(StringBuilder sb, SerializablePropertyMetadata prop, string typePath, string? keptAt)
        {
            string cleanType = prop.PropertyType.Replace("?", "");
            // A list or dictionary member that is no codec type of its own is read as a list record reads it, null included.
            if ((prop.IsList || prop.IsMap) && prop.TypeSerialization is null && !IsPrimitiveType(cleanType))
            {
                string local = $"_entry{ToLocalPart(prop.PropertyName)}";
                _ = EmitSerializablePropertyReader(sb, prop, local, typePath);
                return sb.AppendLine($"value = {local};");
            }

            // A [CborNullable] member is read as null where Write writes null, with the C# `?` or without it, as the list reader reads it;
            // without the `?` the null is the default of the member's type, so a byte memory reads as empty and a type parameter closed over a value type unboxes.
            bool isNullable = prop.IsNullable || prop.IsTypeNullable;
            if (isNullable)
            {
                _ = sb.AppendLine("if (reader.Buffer.Length > 0 && (reader.Buffer[0] == 0xF6 || reader.Buffer[0] == 0xF7))");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine("reader.SkipDataItem();");
                _ = sb.AppendLine(prop.IsTypeNullable ? "value = null;" : $"value = default({prop.PropertyTypeFullName});");
                _ = sb.AppendLine("}");
                _ = sb.AppendLine("else");
                _ = sb.AppendLine("{");
            }

            if (prop.IsOpenGeneric)
            {
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"int _pos = data.Length - reader.Buffer.Length;");
                _ = sb.AppendLine($"value = {GenericSerializationUtilFullname}.ReadAnyWithConsumed<{prop.PropertyType}>(data.Slice(_pos), out int _consumed);");
                _ = sb.AppendLine($"reader = new CborReader(data.Span.Slice(_pos + _consumed));");
                _ = sb.AppendLine("}");
            }
            else if (IsPrimitiveType(cleanType))
            {
                string tempVar = $"_val_{ToLocalPart(prop.PropertyName)}";
                _ = sb.AppendLine($"{cleanType} {tempVar};");
                _ = EmitPrimitivePropertyReader(sb, prop.PropertyType, tempVar, $"{typePath}.{prop.PropertyName}");
                _ = sb.AppendLine($"value = {tempVar};");
            }
            else if (keptAt is not null)
            {
                // A member read through its [CborUnionHint] waits for its discriminant: the map keeps where it starts in keptAt and reads it after the loop.
                _ = sb.AppendLine($"{keptAt} = data.Length - reader.Buffer.Length;");
                _ = sb.AppendLine("reader.SkipDataItem();");
            }
            else
            {
                string nonNullType = prop.NonNullableTypeFullName;
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"int _pos = data.Length - reader.Buffer.Length;");
                _ = sb.AppendLine($"value = {nonNullType}.Read(data.Slice(_pos), out int _consumed);");
                _ = sb.AppendLine($"reader = new CborReader(data.Span.Slice(_pos + _consumed));");
                _ = sb.AppendLine("}");
            }

            if (isNullable)
            {
                _ = sb.AppendLine("}");
            }

            return sb;
        }

        public static StringBuilder EmitPrimitiveOrObjectReader(StringBuilder sb, SerializablePropertyMetadata metadata, string propertyName, string typePath, string errorStart, string errorSlice, string? errorSlot)
        {
            string cleanPropertyType = metadata.PropertyType.Replace("?", "");
            if (metadata.IsOpenGeneric)
            {
                _ = sb.AppendLine($"{errorSlice} = true;");
                return EmitGenericWithTypeParamsReader(sb, metadata.PropertyType, propertyName);
            }
            return IsPrimitiveType(cleanPropertyType)
                ? EmitPrimitivePropertyReader(sb, metadata.PropertyType, propertyName, typePath)
                : EmitObjectPropertyReader(sb, metadata, propertyName, typePath, errorStart, errorSlice, errorSlot);
        }

        public static StringBuilder EmitCustomListReader(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            Dictionary<string, string> propMapping = [];
            bool detectIndefinite = false;

            if (!(metadata.SerializationType == SerializationType.Constr && (metadata.CborIndex is null || metadata.CborIndex < 0)))
            {
                EmitTupleHeader(sb, metadata);
                _ = sb.AppendLine($"int {metadata.BaseIdentifier}ArrayRemaining = arraySize;");
                detectIndefinite = true;

                if (metadata.IsDefinite)
                {
                    _ = sb.AppendLine("if (isIndefiniteArray)");
                    _ = sb.AppendLine($"    throw CborError.Decode(data, 0, \"{metadata.FullyQualifiedName}\", \"definite array\", \"indefinite array\");");
                }
            }

            if (!detectIndefinite)
            {
                _ = sb.AppendLine($"int {metadata.BaseIdentifier}ArrayRemaining = {metadata.Properties.Count};");
            }

            // An indefinite list asks for each member a definite one counts (GetListArityBounds): one without `?`, [CborNullable] or not.
            bool shouldTrackFields = detectIndefinite && metadata.Properties.Any(p => !p.IsTypeNullable);
            bool useFieldMask = shouldTrackFields && metadata.Properties.Count <= 64;
            if (shouldTrackFields)
            {
                _ = sb.AppendLine(useFieldMask ? "ulong fieldsRead = 0;" : $"bool[] fieldsRead = new bool[{metadata.Properties.Count}];");
            }

            // Where the first member starts: a [CborIndex] list refuses another index there.
            if (IndexMember(metadata) is not null) { _ = sb.AppendLine("int _indexStart = data.Length - reader.Buffer.Length;"); }
            int fieldIndex = 0;
            foreach (SerializablePropertyMetadata prop in metadata.Properties)
            {
                string propName = $"{metadata.BaseIdentifier}{ToLocalPart(prop.PropertyName)}";
                propMapping.Add(prop.PropertyName, propName);
                _ = EmitSerializablePropertyReader(sb, prop, propName, metadata.FullyQualifiedName, true, shouldTrackFields, fieldIndex, $"{metadata.BaseIdentifier}ArrayRemaining", useFieldMask);
                fieldIndex++;
            }

            if (shouldTrackFields)
            {
                List<SerializablePropertyMetadata> requiredProps = [.. metadata.Properties.Where(p => !p.IsTypeNullable)];
                foreach (SerializablePropertyMetadata requiredProp in requiredProps)
                {
                    int propIndex = metadata.Properties.ToList().IndexOf(requiredProp);
                    _ = sb.AppendLine(useFieldMask ? $"if ((fieldsRead & (1UL << {propIndex})) == 0)" : $"if (!fieldsRead[{propIndex}])");
                    _ = sb.AppendLine("{");
                    _ = sb.AppendLine($"    throw CborError.Decode(data, data.Length - reader.Buffer.Length, \"{metadata.FullyQualifiedName}.{requiredProp.PropertyName}\", \"required field\", \"missing\");");
                    _ = sb.AppendLine("}");
                }
            }

            // A [CborIndex] list refuses another index, as Write does.
            _ = EmitIndexCheck(sb, metadata, prop => propMapping[prop.PropertyName], "_indexStart");
            if (detectIndefinite) { _ = EmitBreak(sb, "isIndefiniteArray", metadata.FullyQualifiedName, "array"); }
            if (metadata.SerializationType == SerializationType.Constr)
            {
                _ = sb.AppendLine($"if (_indefiniteEnvelope) CborUnionWire.ReadEnvelopeEnd(ref reader, data, \"{metadata.FullyQualifiedName}\");");
            }

            _ = sb.AppendLine($"{metadata.FullyQualifiedName} result;");

            if (metadata.Properties.Count == 0)
            {
                _ = sb.AppendLine($"result = new {metadata.FullyQualifiedName}();");
            }
            else
            {
                _ = sb.AppendLine($"result = new {metadata.FullyQualifiedName}(");
                // A record passes its members in its parameters' order, a class each to the constructor parameter of its name (Parser.InConstructorOrder).
                IOrderedEnumerable<SerializablePropertyMetadata> properties = metadata.Properties.OrderBy(p => p.CreateParameterOrder);
                IEnumerable<string> propStrings = properties.Select(prop => propMapping[prop.PropertyName]);
                _ = sb.AppendLine(string.Join(",\n", propStrings));
                _ = sb.AppendLine(");");
            }

            if (detectIndefinite)
            {
                _ = sb.AppendLine("if (isIndefiniteArray)");
                _ = sb.AppendLine("{");
                _ = sb.AppendLine($"    result.IsIndefinite = true;");
                _ = sb.AppendLine("}");
            }

            _ = EmitReaderValidationAndResult(sb, metadata, "result");

            return sb;
        }

        public static StringBuilder EmitReaderValidationAndResult(StringBuilder sb, SerializableTypeMetadata metadata, string resultName)
        {
            if (metadata.SerializationType == SerializationType.Constr && (HasRuntimeConstrIndex(metadata) || metadata.ConstrIndexProperty == ConstrIndexKind.Assign))
            {
                _ = sb.AppendLine($"{resultName}.{(metadata.ConstrIndexProperty == ConstrIndexKind.Override ? "_constrIndex" : "ConstrIndex")} = constrIndex;");
            }

            // The validator sees the whole value, its constructor index set.
            _ = EmitSerializableTypeValidatorReader(sb, metadata, resultName);

            _ = sb.AppendLine($"bytesConsumed = data.Length - reader.Buffer.Length;");

            // Every type keeps the bytes it was read from, except one whose serialized members can change unseen (Parser.KeepsReadBytes).
            if (metadata.ShouldPreserveRaw)
            {
                _ = sb.AppendLine($"{resultName}.Raw = data[..bytesConsumed];");
            }

            _ = sb.AppendLine($"return {resultName};");
            return sb;
        }
    }
}
