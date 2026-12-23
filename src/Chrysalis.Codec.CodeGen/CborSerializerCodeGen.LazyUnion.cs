using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Chrysalis.Codec.CodeGen;

public sealed partial class CborSerializerCodeGen
{
    private const string UnionAttributeFullName = "System.Runtime.CompilerServices.UnionAttribute";
    private const string UnionWire = "global::Chrysalis.Codec.Serialization.CborUnionWire";
    private const int MaxLazyCases = 127;
    private static readonly string[] ReservedLazyNames = ["Views", "HasValue", "TryGetValue", "Detach"];

    // The lazy form: [CborUnion(typeof(A), typeof(B))] [Union] partial struct. Its case list is the attribute's; a keyword union takes its cases from the compiler.
    private static ImmutableArray<ITypeSymbol> LazyCaseTypes(INamedTypeSymbol symbol, AttributeData union) =>
        symbol.GetAttributes().Any(static attribute => attribute.AttributeClass?.ToDisplayString() == UnionAttributeFullName)
        && union.ConstructorArguments.Length == 1 && !symbol.DeclaringSyntaxReferences.Any(static reference => reference.GetSyntax() is UnionDeclarationSyntax)
            ? [.. union.ConstructorArguments[0].Values.Select(static type => type.Value).OfType<ITypeSymbol>()]
            : [];

    // Why a lazy union is refused (CHCB009), or null: the union's own shape, then each case.
    private static string? LazyRefusal(INamedTypeSymbol union, ImmutableArray<ITypeSymbol> cases, EquatableArray<StructUnionCaseRef> refs, Compilation compilation)
    {
        if (union.IsGenericType || cases.Length > MaxLazyCases)
        {
            return $"a lazy union is not generic and has at most {MaxLazyCases} cases";
        }

        string[] reserved = [.. ReservedLazyNames.Where(name => union.GetMembers(name).Length > 0)];
        if (reserved.Length > 0)
        {
            return $"the member name '{reserved[0]}' is reserved for the generated union";
        }

        for (int i = 0; i < cases.Length; i++)
        {
            INamedTypeSymbol type = (INamedTypeSymbol)cases[i];
            if (refs[i].LocalSymbolKey is null || type.IsGenericType || !type.IsRecord || !type.IsValueType)
            {
                return $"case '{type.Name}' must be a non-generic record struct of the same assembly";
            }

            SerializableTypeMetadata shape = Parser.ParseSymbolWireShape(type, compilation);
            bool listShaped = shape.SerializationType == SerializationType.List;
            bool intKeyed = shape.SerializationType == SerializationType.Map && shape.Properties.Count > 0 && shape.Properties.All(static property => property.PropertyKeyInt is not null);
            if (type.GetMembers().OfType<IFieldSymbol>().Any(static field => !field.IsStatic) || shape.CborTag is not null || !(listShaped || intKeyed))
            {
                return $"case '{type.Name}' must be a list or an integer-keyed map, with no tag and no instance state of its own";
            }
        }

        return null;
    }

    internal static partial class Emitter
    {
        // The view state of a case of a lazy union: the flag, a slice property per member, equality by the bytes.
        internal static StringBuilder EmitViewState(StringBuilder sb, SerializableTypeMetadata metadata)
        {
            _ = sb.AppendLine("internal bool _isView { get; init; }");
            for (int i = 0; i < metadata.Properties.Count; i++)
            {
                SerializablePropertyMetadata property = metadata.Properties[i];
                string find = metadata.SerializationType == SerializationType.Map
                    ? $"MapValue(_raw, {property.PropertyKeyInt!.Value.ToString(CultureInfo.InvariantCulture)})"
                    : $"ListItem(_raw, {i.ToString(CultureInfo.InvariantCulture)})";
                _ = sb.AppendLine($"internal global::System.ReadOnlyMemory<byte> {property.PropertyName}Bytes => _isView ? global::Chrysalis.Codec.Serialization.CborViewWalk.{find} : _field{i.ToString(CultureInfo.InvariantCulture)};");
            }

            _ = sb.AppendLine($"public bool Equals({metadata.Indentifier} other) => _raw.Equals(other._raw);");
            _ = sb.AppendLine("public override int GetHashCode() => _raw.GetHashCode();");
            return sb;
        }

        // The case number of a hint whose property is a lazy union of this assembly, 0 otherwise: the hinted member is then wrapped under that number and its case is not read.
        internal static int HintLazyCase(SerializablePropertyMetadata property, int slot) => slot < property.UnionHintLazyCases.Count ? property.UnionHintLazyCases[slot] : 0;

        private const string RawIsIndefinite = "!_raw.IsEmpty && _raw.Span[global::Chrysalis.Codec.Serialization.CborViewWalk.TagLength(_raw.Span)] is 0x9F or 0xBF";

        internal const string ViewIsIndefinite = "public bool IsIndefinite => _isView ? " + RawIsIndefinite + " : _isIndefinite;";

        // A case with a validator: the wrap runs it on the view and throws what Read throws.
        internal static StringBuilder EmitValidateView(StringBuilder sb, SerializableTypeMetadata metadata) =>
            sb.AppendLine($"internal void __ValidateView() {{ if (!new {metadata.Validator}().Validate(this)) {{ throw __CborValidationError(_raw.Length); }} }}");

        // The check Write makes of a case's stored bytes: the call UnionEmitter.EmitCaseCheck makes for a struct case, over the union's own bytes
        // (the declared index, item count and tag of a list case, else that bytes exist). That helper is private to UnionEmitter, so the call is repeated here once;
        // LazyWriteChecksEachCaseAsAKeywordUnionDoes fails if the two drift apart.
        private static string LazyCaseCheck(SerializableTypeMetadata child, string path)
        {
            if (child.SerializationType != SerializationType.List || child.CborIndex is not >= 0)
            {
                return $"{UnionWire}.CheckCase(data._raw, \"{path}\");";
            }

            TryGetListArityBounds(child, out int min, out int max);
            string tag = child.CborTag is int value ? value.ToString(CultureInfo.InvariantCulture) : "null";
            return $"{UnionWire}.CheckCase(data._raw, \"{path}\", {child.CborIndex.Value.ToString(CultureInfo.InvariantCulture)}, {min.ToString(CultureInfo.InvariantCulture)}, {max.ToString(CultureInfo.InvariantCulture)}, {tag});";
        }

        private static GeneratedType EmitLazyUnion(SerializableTypeMetadata metadata, ImmutableDictionary<string, SerializableTypeMetadata>? typeRegistry)
        {
            string name = metadata.Indentifier;
            string selfDoc = EscapeXml(name);
            string path = NormalizeTypeName(metadata.FullyQualifiedName);
            StringBuilder readSb = new();
            StringBuilder helpers = new();
            DiagnosticDescriptor? diagnostic = EmitSerializableTypeReader(readSb, metadata, typeRegistry, helpers);
            StringBuilder wrap = new();
            StringBuilder members = new();
            StringBuilder values = new();
            StringBuilder names = new();
            StringBuilder checks = new();
            // Every lazy union but Block is a view at the match, its TryGetValue marked for inlining, so that a switch need not keep a case record in its frame; a caller reads a block whole, so Block is indexed at the match.
            bool hasEra = NormalizeTypeName(metadata.FullyQualifiedName) == "Chrysalis.Codec.Types.Cardano.Core.Transaction.Transaction"; // the era a transaction was read under rides in one byte beside the case, as the case views carry it as SelectedEra
            bool viewAtMatch = path != "Chrysalis.Codec.Types.Cardano.Core.Block";
            for (int i = 0; i < metadata.ChildTypes.Count; i++)
            {
                SerializableTypeMetadata child = metadata.ChildTypes[i];
                string number = (i + 1).ToString(CultureInfo.InvariantCulture);
                string type = child.FullyQualifiedName;
                bool isList = child.SerializationType == SerializationType.List;
                _ = members.AppendLine($"/// <summary>Creates a <c>{selfDoc}</c> from a <c>{EscapeXml(child.Indentifier)}</c> case, keeping the case's bytes.</summary>");
                bool keepsEra = hasEra && IsTransactionEnvelope(type);
                string eraArg = keepsEra ? ", (byte)(value.SelectedEra ?? default(global::Chrysalis.Codec.Types.Cardano.Core.Era))" : hasEra ? ", (byte)global::Chrysalis.Codec.Types.Cardano.Core.Era.Dijkstra" : "";
                _ = members.AppendLine($"public {name}({type} value) : this(value.Raw, {number}{eraArg})");
                _ = members.AppendLine("{");
                _ = members.AppendLine("}");
                // A list case is indexed by a helper that refuses as the wrapped read of a hinted member did: a reader error becomes a CborDecodeException.
                string view = $"new {type} {{ _raw = _raw, _isView = true{(keepsEra ? ", SelectedEra = SelectedEra" : "")} }}";
                string indexed = hasEra ? view : isList ? $"__Index{number}(_raw)" : $"{type}.Read(_raw, out _)";
                if (isList && !hasEra)
                {
                    _ = members.AppendLine($"private static {type} __Index{number}(global::System.ReadOnlyMemory<byte> raw)");
                    _ = members.AppendLine("{").AppendLine($"try {{ return {type}.Read(raw, out _); }}");
                    _ = members.AppendLine("catch (global::System.Exception error) when (error is not global::Chrysalis.Codec.Serialization.CborDecodeException && global::Chrysalis.Codec.Serialization.CborError.IsDecodeFailure(error))");
                    _ = members.AppendLine($"{{ throw global::Chrysalis.Codec.Serialization.CborError.Field(error, raw, raw, \"{path}\", global::Chrysalis.Codec.Serialization.CborError.Expected(typeof({type}))); }}");
                    _ = members.AppendLine("}");
                }
                _ = values.AppendLine($"{number} => (object)(_raw.IsEmpty ? default({type}) : {indexed}),");
                _ = names.AppendLine($"{number} => \"{EscapeStringLiteral(metadata.BaseIdentifier)}({EscapeStringLiteral(child.Indentifier)})\",");

                // The wrap: a definite item count in the case's bounds, the case's validator.
                StringBuilder body = new();
                if (isList)
                {
                    TryGetListArityBounds(child, out int min, out int max);
                    _ = body.AppendLine($"{UnionWire}.CheckItemCount(raw, \"{path}\", {min.ToString(CultureInfo.InvariantCulture)}, {max.ToString(CultureInfo.InvariantCulture)});");
                }
                if (child.Validator is not null)
                {
                    _ = body.AppendLine($"new {type} {{ _raw = raw, _isView = true }}.__ValidateView();");
                }
                if (body.Length > 0)
                {
                    _ = wrap.AppendLine($"case {number}:").Append(body).AppendLine("break;");
                }

                _ = checks.AppendLine($"case {number}:");
                if (child.SerializationType == SerializationType.Map && child.Properties.All(static property => property.IsOmittedWhenNull))
                {
                    _ = checks.AppendLine($"if (data._raw.IsEmpty) {{ {type}.Write(output, default({type})); return; }}");
                }
                _ = checks.AppendLine(LazyCaseCheck(child, path)).AppendLine("break;");


                _ = members.AppendLine($"/// <summary>Gives the <c>{EscapeXml(child.Indentifier)}</c> case without boxing{(viewAtMatch ? ", as a view of the bytes." : ", indexed.")}</summary>");
                if (viewAtMatch)
                {
                    _ = members.AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
                }
                _ = members.AppendLine($"public bool TryGetValue(out {type} value)");
                _ = members.AppendLine("{");
                _ = members.AppendLine($"if ((_kind & 127) == {number})");
                _ = members.AppendLine("{");
                _ = members.AppendLine(!viewAtMatch
                    ? $"value = _raw.IsEmpty ? default : (_kind & 128) != 0 ? {view} : {indexed};"
                    : $"value = _raw.IsEmpty ? default : {view};");
                _ = members.AppendLine("return true;");
                _ = members.AppendLine("}");
                _ = members.AppendLine("global::System.Runtime.CompilerServices.Unsafe.SkipInit(out value);");
                _ = members.AppendLine("return false;");
                _ = members.AppendLine("}");
            }

            string wrapBlock = wrap.Length == 0 ? "" : "switch (kind)\n{\n" + wrap + "}";
            string namespaceLine = metadata.Namespace is null ? "" : "namespace " + metadata.Namespace + ";";
            string eraField = hasEra ? "\nprivate readonly byte _era;" : "";
            string eraParam = hasEra ? ", byte era = 0" : "";
            string eraSet = hasEra ? "\n_era = era;" : "";
            string eraPass = hasEra ? ", _era" : "";
            string eraEquals = hasEra ? " && _era == other._era" : "";
            string eraEqualsDoc = hasEra ? ", read under the same era" : "";
            string eraMember = hasEra ? "\ninternal global::Chrysalis.Codec.Types.Cardano.Core.Era? SelectedEra => _era == 0 ? null : (global::Chrysalis.Codec.Types.Cardano.Core.Era)_era;" : "";
            StringBuilder sb = new();
            _ = sb.Append($$"""
                // <auto-generated/>
                #nullable enable
                using System;
                using SAIB.Cbor.Serialization;
                using Chrysalis.Codec.Serialization;

                {{namespaceLine}}
                /// <remarks>
                /// A lazy union borrows the input <c>ReadOnlyMemory&lt;byte&gt;</c> backing buffer and decodes nothing until a member of a case is read.
                /// Keep that backing storage valid and unmodified while the union is in use; <c>Detach()</c> copies it.
                /// </remarks>
                public readonly partial struct {{name}} : global::System.Runtime.CompilerServices.IUnion, global::System.IEquatable<{{name}}>
                {
                private readonly global::System.ReadOnlyMemory<byte> _raw;
                private readonly byte _kind;{{eraField}}

                private {{name}}(global::System.ReadOnlyMemory<byte> raw, byte kind{{eraParam}})
                {
                _raw = raw;
                _kind = kind;{{eraSet}}
                }

                internal {{name}}(byte kind, global::System.ReadOnlyMemory<byte> raw) : this(raw, kind)
                {
                {{wrapBlock}}
                }

                internal {{name}} Views => new(_raw, (byte)(_kind | 128){{eraPass}});{{eraMember}}

                /// <summary>Gets a value indicating whether this union holds a case.</summary>
                public bool HasValue => (_kind & 127) != 0;

                /// <summary>Gets the indexed case as an <c>object</c>, or <c>null</c> for the default value; every call decodes and boxes, so match with <c>switch</c> or <c>is</c> on the case types instead.</summary>
                public object? Value => (_kind & 127) switch
                {
                {{values}}_ => null
                };

                /// <inheritdoc/>
                public global::System.ReadOnlyMemory<byte> Raw => _raw;
                /// <inheritdoc/>
                ulong global::Chrysalis.Codec.Serialization.ICborType.ConstrIndex => 0;
                /// <inheritdoc/>
                bool global::Chrysalis.Codec.Serialization.ICborType.IsIndefinite => HasValue && {{RawIsIndefinite}};

                {{members}}
                /// <inheritdoc/>
                public bool Equals({{name}} other) => ((_kind ^ other._kind) & 127) == 0 && _raw.Equals(other._raw){{eraEquals}};
                /// <inheritdoc/>
                public override bool Equals(object? obj) => obj is {{name}} other && Equals(other);
                /// <inheritdoc/>
                public override int GetHashCode() => global::System.HashCode.Combine(_kind & 127, _raw{{eraPass}});
                /// <summary>Determines whether two <c>{{selfDoc}}</c> values hold the same case over the same bytes{{eraEqualsDoc}}.</summary>
                public static bool operator ==({{name}} left, {{name}} right) => left.Equals(right);
                /// <summary>Determines whether two <c>{{selfDoc}}</c> values differ.</summary>
                public static bool operator !=({{name}} left, {{name}} right) => !left.Equals(right);
                /// <inheritdoc/>
                public override string ToString() => (_kind & 127) switch
                {
                {{names}}_ => "{{EscapeStringLiteral(metadata.BaseIdentifier)}}(default)"
                };

                /// <summary>Copies the bytes once into a new array and returns this union over the copy, which no longer depends on the source buffer; call it when the source buffer will be reused or freed, for example a pooled network buffer.</summary>
                public {{name}} Detach() => new(_raw.ToArray(), (byte)(_kind & 127){{eraPass}});

                {{helpers}}{{readSb}}
                /// <summary>Writes a <c>{{selfDoc}}</c> instance as its bytes, after the check of its case.</summary>
                public static void Write(global::System.Buffers.IBufferWriter<byte> output, {{name}} data)
                {
                switch (data._kind & 127)
                {
                {{checks}}default:
                throw {{UnionWire}}.Uninitialized("{{path}}");
                }
                global::System.Buffers.BuffersExtensions.Write(output, data._raw.Span);
                }
                }

                """);
            return new(metadata.FullyQualifiedName, metadata.ToString(), sb.ToString(), diagnostic);
        }
    }
}
