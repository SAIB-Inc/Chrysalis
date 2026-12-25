using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Chrysalis.Codec.CodeGen;

public sealed partial class CborSerializerCodeGen
{
    private static class Parser
    {
        public const string CborSerializable = "Chrysalis.Codec.Serialization.Attributes.CborSerializableAttribute";
        public const string CborHash = "Chrysalis.Codec.Serialization.Attributes.CborHashAttribute";
        public const string CborUnionFullName = "Chrysalis.Codec.Serialization.Attributes.CborUnionAttribute";
        public const string CborMapFullName = "Chrysalis.Codec.Serialization.Attributes.CborMapAttribute";
        public const string CborListFullName = "Chrysalis.Codec.Serialization.Attributes.CborListAttribute";
        public const string CborConstrFullName = "Chrysalis.Codec.Serialization.Attributes.CborConstrAttribute";
        public const string CborTagFullName = "Chrysalis.Codec.Serialization.Attributes.CborTagAttribute";
        public const string CborIndexFullName = "Chrysalis.Codec.Serialization.Attributes.CborIndexAttribute";
        public const string CborOrderFullName = "Chrysalis.Codec.Serialization.Attributes.CborOrderAttribute";
        public const string CborPropertyFullName = "Chrysalis.Codec.Serialization.Attributes.CborPropertyAttribute";
        public const string CborNullableFullName = "Chrysalis.Codec.Serialization.Attributes.CborNullableAttribute";
        public const string CborSizeFullName = "Chrysalis.Codec.Serialization.Attributes.CborSizeAttribute";
        public const string CborIndefiniteFullName = "Chrysalis.Codec.Serialization.Attributes.CborIndefiniteAttribute";
        public const string CborDefiniteFullName = "Chrysalis.Codec.Serialization.Attributes.CborDefiniteAttribute";
        public const string ICborTypeFullName = "Chrysalis.Codec.Serialization.ICborType";
        public const string CborLedgerText = "Chrysalis.Codec.Serialization.Attributes.CborLedgerTextAttribute";
        public const string CborUnionHint = "CborUnionHint";
        public const string CborUnionHintAttribute = "CborUnionHintAttribute";
        public const string PlutusData = "Chrysalis.Codec.Serialization.Attributes.PlutusDataAttribute";
        public const string ICborValidatorFullName = "Chrysalis.Codec.Serialization.ICborValidator`1";

        private static readonly SymbolDisplayFormat NullableDisplayFormat =
            SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        public static SerializableTypeMetadata ParseSerializableType(TypeDeclarationSyntax tds, INamedTypeSymbol typeSymbol, SemanticModel model,
            TypeDeclarationSyntax[] parts)
        {
            ImmutableArray<AttributeData> attrs = typeSymbol.GetAttributes();
            bool hasSemanticUnion = FindAttr(attrs, CborUnionFullName) is not null;
            string baseNamespace = DisplayNamespace(typeSymbol.ContainingNamespace);
            (string path, string parentTypeParams) = GetFullNamespaceWithParentsAndTypeParams(typeSymbol);
            string keyword = tds.Keyword.ToFullString().Trim();
            // A partial record struct need not repeat readonly on every declaration.
            if (tds.IsKind(SyntaxKind.RecordStructDeclaration))
            {
                keyword = "readonly record struct";
            }
            else if (tds is UnionDeclarationSyntax && hasSemanticUnion)
            {
                keyword = "readonly union";
            }

            string? @namespace = baseNamespace.Length == 0 ? null : baseNamespace;
            string? typeParams = tds.TypeParameterList?.ToString() ?? parentTypeParams;
            string baseIdentifier = tds.Identifier.Text;
            string identifier = $"{baseIdentifier}{typeParams}";
            string fullyQualifiedName = string.IsNullOrEmpty(path) ? baseIdentifier : $"{path}.{baseIdentifier}";
            if (string.IsNullOrEmpty(parentTypeParams))
            {
                fullyQualifiedName = $"{fullyQualifiedName}{typeParams}";
            }

            (SerializationType serializationType, int? cborTag, int? cborIndex, bool isIndefinite, bool isDefinite, int? definiteSize) = ParseWireAttributes(attrs);
            string? validatorFullyQualifiedName = FindValidatorForType(typeSymbol, model.Compilation, out EquatableArray<RefusedValidator> refusedValidators);

            IEnumerable<SerializablePropertyMetadata> properties = GetPropertyMetadata(tds, model, parts);
            properties = InConstructorOrder(typeSymbol, serializationType, [.. properties]);
            if (serializationType == SerializationType.Constr)
            {
                properties = properties.Select(WithPlutusBoundedBytesSize);
            }

            if ((isDefinite && serializationType == SerializationType.List) || serializationType == SerializationType.Container)
            {
                properties = properties.Select(WithWrittenNull);
            }

            EquatableArray<SerializablePropertyMetadata> members = new(properties);
            return new SerializableTypeMetadata(
                baseIdentifier,
                identifier,
                @namespace,
                typeParams,
                fullyQualifiedName,
                keyword,
                cborTag,
                cborIndex,
                isIndefinite,
                isDefinite,
                definiteSize,
                serializationType,
                validatorFullyQualifiedName,
                KeepsReadBytes(typeSymbol, members)
            )
            {
                IsValueType = typeSymbol.IsValueType,
                IsAbstract = typeSymbol.IsAbstract,
                ConstrIndexProperty = FindConstrIndexKind(typeSymbol),
                RefusedValidators = refusedValidators,
                Properties = members
            };
        }

        public static SerializableTypeMetadata ParseSymbolWireShape(INamedTypeSymbol boundSymbol, Compilation compilation)
        {
            ImmutableArray<AttributeData> attrs = boundSymbol.GetAttributes();
            bool hasSerializable = FindAttr(attrs, CborSerializable) is not null || FindAttr(attrs, PlutusData) is not null;

            string? @namespace = boundSymbol.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : null;
            string typeParams = boundSymbol.TypeArguments.Length > 0
                ? "<" + string.Join(", ", boundSymbol.TypeArguments.Select(ta => ta.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))) + ">"
                : "";
            string identifier = boundSymbol.Name + typeParams;
            string fqName = boundSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string keyword = boundSymbol.IsValueType
                ? (boundSymbol.IsRecord ? "readonly record struct" : boundSymbol.IsReadOnly ? "readonly struct" : "struct")
                : (boundSymbol.IsRecord ? "record" : "class");

            if (!hasSerializable)
            {
                return new SerializableTypeMetadata(
                    boundSymbol.Name, identifier, @namespace, string.IsNullOrEmpty(typeParams) ? null : typeParams, fqName, keyword,
                    null, null, false, false, null, SerializationType.Container, null, true)
                {
                    IsValueType = boundSymbol.IsValueType
                };
            }

            (SerializationType serializationType, int? cborTag, int? cborIndex, bool isIndefinite, bool isDefinite, int? definiteSize) = ParseWireAttributes(attrs);
            bool hasAmbiguousWireOrder = false;

            IEnumerable<SerializablePropertyMetadata> properties;
            INamedTypeSymbol orig = boundSymbol.OriginalDefinition;
            if (SymbolEqualityComparer.Default.Equals(orig.ContainingAssembly, compilation.Assembly) && orig.DeclaringSyntaxReferences.Length > 0)
            {
                TypeDeclarationSyntax[] parts = [.. orig.DeclaringSyntaxReferences
                    .OrderBy(r => r.SyntaxTree.FilePath, StringComparer.Ordinal)
                    .ThenBy(r => r.Span.Start)
                    .Select(r => (TypeDeclarationSyntax)r.GetSyntax())];
                TypeDeclarationSyntax payload = parts.OfType<RecordDeclarationSyntax>().FirstOrDefault(p => p.ParameterList is not null) ?? parts[0];
                SemanticModel model = compilation.GetSemanticModel(payload.SyntaxTree);
                IEnumerable<SerializablePropertyMetadata> origProps = GetPropertyMetadata(payload, model, parts);
                properties = SymbolEqualityComparer.Default.Equals(boundSymbol, orig)
                    ? origProps
                    : origProps.Select(origProp =>
                    {
                        IPropertySymbol? boundProp = boundSymbol.GetMembers(Emitter.ToLocalPart(origProp.PropertyName)).OfType<IPropertySymbol>().FirstOrDefault();
                        ITypeSymbol? boundType = boundProp?.Type;
                        string? propType = boundType?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) ?? origProp.PropertyType;
                        SerializablePropertyMetadata rebuilt = BuildPropertyMetadata(
                            origProp.PropertyName, propType, boundType, origProp.IsNullable, origProp.IsIndefinite,
                            origProp.IsDefinite, origProp.Size, origProp.Order, origProp.PropertyKeyString,
                            origProp.PropertyKeyInt, origProp.IsLedgerText, boundProp);
                        return rebuilt with
                        {
                            CreateParameterOrder = origProp.CreateParameterOrder,
                            UnionHints = origProp.UnionHints,
                            UnionHintDiscriminantProperty = origProp.UnionHintDiscriminantProperty
                        };
                    });
            }
            else
            {
                properties = ExtractExternalProperties(boundSymbol, serializationType, cborIndex, out hasAmbiguousWireOrder);
            }

            if (serializationType == SerializationType.Constr)
            {
                properties = properties.Select(WithPlutusBoundedBytesSize);
            }

            if ((isDefinite && serializationType == SerializationType.List) || serializationType == SerializationType.Container)
            {
                properties = properties.Select(WithWrittenNull);
            }

            return new SerializableTypeMetadata(
                boundSymbol.Name, identifier, @namespace, string.IsNullOrEmpty(typeParams) ? null : typeParams, fqName, keyword,
                cborTag, cborIndex, isIndefinite, isDefinite, definiteSize, serializationType, null, true)
            {
                IsValueType = boundSymbol.IsValueType,
                HasAmbiguousExternalWireOrder = hasAmbiguousWireOrder,
                Properties = new(properties)
            };
        }

        private static List<SerializablePropertyMetadata> ExtractExternalProperties(
            INamedTypeSymbol boundSymbol, SerializationType serializationType, int? cborIndex, out bool hasAmbiguousWireOrder)
        {
            hasAmbiguousWireOrder = false;
            List<IPropertySymbol> instanceProps = [.. boundSymbol.GetMembers().OfType<IPropertySymbol>()
                .Where(p => !p.IsStatic && !p.IsIndexer && !IsCodecMember(p.Name))];
            Dictionary<string, IPropertySymbol> propByName = [];
            foreach (IPropertySymbol prop in instanceProps)
            {
                if (!propByName.ContainsKey(prop.Name)) { propByName[prop.Name] = prop; }
            }

            List<(IPropertySymbol Prop, ImmutableArray<AttributeData> Attrs)> selected = [];
            IMethodSymbol? primaryCtor = boundSymbol.IsRecord
                ? boundSymbol.InstanceConstructors
                    .Where(c => c.Parameters.Length > 0
                        && !(c.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, boundSymbol))
                        && c.Parameters.All(p => propByName.ContainsKey(p.Name)))
                    .OrderByDescending(c => c.Parameters.Length)
                    .FirstOrDefault()
                : null;

            if (primaryCtor is not null)
            {
                HashSet<string> used = [with(StringComparer.Ordinal)];
                foreach (IParameterSymbol param in primaryCtor.Parameters)
                {
                    IPropertySymbol prop = propByName[param.Name];
                    _ = used.Add(prop.Name);
                    selected.Add((prop, [.. param.GetAttributes(), .. prop.GetAttributes()]));
                }
                foreach (IPropertySymbol prop in instanceProps)
                {
                    if (used.Contains(prop.Name)) { continue; }
                    ImmutableArray<AttributeData> pAttrs = prop.GetAttributes();
                    if (FindAttr(pAttrs, CborOrderFullName) is not null || FindAttr(pAttrs, CborPropertyFullName) is not null)
                    {
                        selected.Add((prop, pAttrs));
                    }
                }
            }
            else
            {
                bool skipDyn = serializationType == SerializationType.Constr && (cborIndex is null or < 0);
                HashSet<string> explicitNames = [with(StringComparer.Ordinal)];
                foreach (IPropertySymbol p in instanceProps)
                {
                    ImmutableArray<AttributeData> a = p.GetAttributes();
                    if (FindAttr(a, CborOrderFullName) is not null || FindAttr(a, CborPropertyFullName) is not null) { _ = explicitNames.Add(p.Name); }
                }

                List<HashSet<string>> sets = [];
                foreach (IMethodSymbol m in boundSymbol.GetMembers("Create").OfType<IMethodSymbol>().Where(m =>
                    m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.Arity == 0 && SymbolEqualityComparer.Default.Equals(m.ReturnType, boundSymbol)
                    && (!skipDyn || (m.Parameters.Length > 0 && m.Parameters[0].Type.SpecialType == SpecialType.System_Int32))))
                {
                    HashSet<string> matched = [with(StringComparer.Ordinal)];
                    bool ok = (skipDyn ? m.Parameters.Skip(1) : m.Parameters).All(param =>
                    {
                        if (param.RefKind != RefKind.None) { return false; }
                        IPropertySymbol[] hits = [.. instanceProps.Where(p => Emitter.ToCreateParameterName(p.Name) == param.Name && SymbolEqualityComparer.Default.Equals(param.Type, p.Type))];
                        return hits.Length == 1 && matched.Add(hits[0].Name);
                    });
                    if (ok && explicitNames.All(matched.Contains) && !sets.Any(s => s.SetEquals(matched))) { sets.Add(matched); }
                }

                HashSet<string>? picked = sets.Count == 1 ? sets[0]
                    : sets.Count > 1 && explicitNames.Count > 0 ? sets.FirstOrDefault(s => s.Count == explicitNames.Count) : null;
                if (sets.Count > 1 && picked is null) { hasAmbiguousWireOrder = true; picked = explicitNames; }

                foreach (IPropertySymbol prop in instanceProps)
                {
                    ImmutableArray<AttributeData> pAttrs = prop.GetAttributes();
                    bool keep = picked is not null ? picked.Contains(prop.Name)
                        : explicitNames.Contains(prop.Name) || (explicitNames.Count == 0 && serializationType == SerializationType.Container && prop.SetMethod is not null);
                    if (keep) { selected.Add((prop, pAttrs)); }
                }
            }

            List<SerializablePropertyMetadata> props = [with(selected.Count)];
            foreach ((IPropertySymbol prop, ImmutableArray<AttributeData> attrs) in selected)
            {
                string propType = prop.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                props.Add(BuildPropertyMetadata(prop.Name, propType, prop.Type, attrs, FindAttr(attrs, CborLedgerText) is not null, prop));
            }

            if (serializationType == SerializationType.List && props.Count >= 2)
            {
                for (int i = 0; i < props.Count; i++)
                {
                    if (!props[i].Order.HasValue || (i > 0 && props[i].Order!.Value <= props[i - 1].Order!.Value))
                    {
                        hasAmbiguousWireOrder = true;
                        break;
                    }
                }
            }

            return props;
        }

        // The members every CBOR type has from ICborType, and a record's EqualityContract: never a field of the wire shape.
        private static bool IsCodecMember(string name) => name is "EqualityContract" or "Raw" or "ConstrIndex" or "IsIndefinite";

        // The settable properties the generator neither writes nor reads, nearest first: with includeOwn, the type's own (a record's body property that is not
        // a field, every one of a plain struct's; a class takes every property it declares), then each base's whose setter the type reaches; a nearer property
        // of the same name hides a base's. A computed property has no setter.
        public static IEnumerable<IPropertySymbol> LeftOutMembers(INamedTypeSymbol typeSymbol, bool includeOwn,
            EquatableArray<SerializablePropertyMetadata> properties, Compilation compilation)
        {
            HashSet<string> names = new(properties.Select(static property => property.PropertyName.TrimStart('@')), StringComparer.Ordinal);
            for (INamedTypeSymbol? type = includeOwn ? typeSymbol : typeSymbol.BaseType; type is not null; type = type.BaseType)
            {
                foreach (IPropertySymbol property in type.GetMembers().OfType<IPropertySymbol>())
                {
                    if (property is { IsStatic: false, IsIndexer: false } && names.Add(property.Name) && property.SetMethod is { } setter
                        && !IsCodecMember(property.Name) && compilation.IsSymbolAccessibleWithin(setter, typeSymbol))
                    {
                        yield return property;
                    }
                }
            }
        }

        private static AttributeData? FindAttr(ImmutableArray<AttributeData> attrs, string fullName) =>
            attrs.FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == fullName);

        private static int? GetIntArg(AttributeData? attr) =>
            attr is { ConstructorArguments.Length: > 0 } && attr.ConstructorArguments[0].Kind != TypedConstantKind.Array
                && attr.ConstructorArguments[0].Value is int val ? val : null;

        private static (SerializationType SerializationType, int? CborTag, int? CborIndex, bool IsIndefinite, bool IsDefinite, int? DefiniteSize)
            ParseWireAttributes(ImmutableArray<AttributeData> attrs)
        {
            AttributeData? constr = FindAttr(attrs, CborConstrFullName) ?? FindAttr(attrs, PlutusData);
            AttributeData? definite = FindAttr(attrs, CborDefiniteFullName);
            SerializationType serializationType = FindAttr(attrs, CborMapFullName) is not null ? SerializationType.Map
                : FindAttr(attrs, CborListFullName) is not null ? SerializationType.List
                : FindAttr(attrs, CborUnionFullName) is not null ? SerializationType.Union
                : constr is not null ? SerializationType.Constr
                : SerializationType.Container;
            return (serializationType, GetIntArg(FindAttr(attrs, CborTagFullName)), GetIntArg(FindAttr(attrs, CborIndexFullName)) ?? GetIntArg(constr),
                FindAttr(attrs, CborIndefiniteFullName) is not null, definite is not null, GetIntArg(definite));
        }

        private const int PlutusBoundedBytesSize = 64;

        private static int CoveredByteStrings(SerializablePropertyMetadata property) =>
            new[] { property.PropertyType, property.ListItemTypeFullName, property.MapKeyTypeFullName, property.MapValueTypeFullName }.Count(IsByteString);

        // A field of a constructor is Plutus data: its byte strings are written in 64-byte chunks, and a byte string, list, CborList<T> or untagged [CborList] field takes no tag when read.
        private static SerializablePropertyMetadata WithPlutusBoundedBytesSize(SerializablePropertyMetadata property) =>
            (property.Size is null && CoveredByteStrings(property) > 0 ? property with { Size = PlutusBoundedBytesSize } : property) with { PlutusKind = IsByteString(property.PropertyType) ? "byte string" : property.IsList || property.CborList is not null || property.IsUntaggedTuple ? "array" : null };

        // A [CborDefinite] list has a fixed length, and a one-member type has no count that could leave its member out, so each C#-nullable field of either is written as null when it is null.
        private static SerializablePropertyMetadata WithWrittenNull(SerializablePropertyMetadata property) =>
            property.IsTypeNullable ? property with { IsNullable = true } : property;

        private static bool IsByteString(string? type) => type is not null && (type.Replace("?", "") == "byte[]" || Emitter.IsReadOnlyMemoryByteType(type));

        public static bool HidesUnchunkedBytes(SerializablePropertyMetadata property) =>
            ByteStringCount(property.PropertyTypeFullName) > CoveredByteStrings(property);

        // A field that is the whole array of a constructor's fields: a CborList<T>, or a list or array that declares no wire shape of its own and is no byte string.
        public static bool HoldsConstrFields(SerializablePropertyMetadata property) =>
            property.CborList is not null || (property.IsList && property.TypeSerialization is null && !IsByteString(property.PropertyType));

        private static int ByteStringCount(string type) => ((type.Length - type.Replace("byte[]", "").Length) / "byte[]".Length)
            + ((type.Length - type.Replace("ReadOnlyMemory<byte>", "").Length) / "ReadOnlyMemory<byte>".Length);

        // The validator the generated code runs: the first by name of those that check the type itself. Every other one that checks the type
        // (CHCB016), or another construction of its generic definition (CHCB015), is refused rather than never run.
        private static string? FindValidatorForType(INamedTypeSymbol typeSymbol, Compilation compilation, out EquatableArray<RefusedValidator> refused)
        {
            (INamedTypeSymbol Type, ITypeSymbol Checked)[] validators = [.. Validators.GetValue(compilation, FindValidators)
                .Where(validator => SymbolEqualityComparer.Default.Equals(validator.Checked.OriginalDefinition, typeSymbol.OriginalDefinition))];
            INamedTypeSymbol? runs = validators.FirstOrDefault(validator => SymbolEqualityComparer.Default.Equals(validator.Checked, typeSymbol)).Type;
            refused = new(validators
                .Where(validator => !SymbolEqualityComparer.Default.Equals(validator.Checked, typeSymbol) || !SymbolEqualityComparer.Default.Equals(validator.Type, runs))
                .Select(validator => SymbolEqualityComparer.Default.Equals(validator.Checked, typeSymbol)
                    ? new RefusedValidator(SecondValidator, validator.Type.ToDisplayString(), runs!.ToDisplayString())
                    : new RefusedValidator(GenericTypeValidator, validator.Type.ToDisplayString(), validator.Checked.ToDisplayString())));
            return runs?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        }

        // Every validator the compilation declares, with the type it checks, by name. Each serializable type asks for its own, so all type symbols are walked once for a compilation
        // and not once for a type; the table lets go of the list together with the compilation, whose symbols it holds.
        private static readonly ConditionalWeakTable<Compilation, (INamedTypeSymbol Type, ITypeSymbol Checked)[]> Validators = new();

        private static (INamedTypeSymbol Type, ITypeSymbol Checked)[] FindValidators(Compilation compilation)
        {
            INamedTypeSymbol? openValidatorInterface = compilation.GetTypeByMetadataName(ICborValidatorFullName);
            return [.. compilation
                .GetSymbolsWithName(_ => true, SymbolFilter.Type)
                .OfType<INamedTypeSymbol>()
                .Where(static type => !type.IsAbstract)
                .SelectMany(type => type.AllInterfaces
                    .Where(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, openValidatorInterface))
                    .Select(i => (Type: type, Checked: i.TypeArguments[0])))
                .OrderBy(static validator => validator.Type.ToDisplayString(), StringComparer.Ordinal)];
        }

        private static IEnumerable<SerializablePropertyMetadata> GetPropertyMetadata(TypeDeclarationSyntax tds, SemanticModel model,
            TypeDeclarationSyntax[] parts)
        {
            SemanticModel ModelFor(TypeDeclarationSyntax part) => part.SyntaxTree == model.SyntaxTree ? model : model.Compilation.GetSemanticModel(part.SyntaxTree);

            if (tds is ClassDeclarationSyntax)
            {
                // The members of a class of several parts go in [CborOrder] order, as a record's do, not in the order of its files.
                IEnumerable<SerializablePropertyMetadata> members = parts.OfType<ClassDeclarationSyntax>().SelectMany(part => GetClassPropertyMetadata(part, ModelFor(part)));
                return parts.OfType<ClassDeclarationSyntax>().Count(static part => part.Members.OfType<PropertyDeclarationSyntax>().Any()) < 2
                    ? members : members.OrderBy(static property => property.Order ?? int.MaxValue);
            }
            if (tds is not RecordDeclarationSyntax record)
            {
                return [];
            }

            List<SerializablePropertyMetadata> properties = [.. GetRecordParameterMetadata(record, model)];
            int positionalCount = properties.Count;
            int contributingParts = positionalCount == 0 ? 0 : 1;
            HashSet<string> names = new(properties.Select(property => property.PropertyName), StringComparer.Ordinal);
            foreach (RecordDeclarationSyntax part in parts.OfType<RecordDeclarationSyntax>())
            {
                int previousCount = properties.Count;
                properties.AddRange(GetRecordBodyPropertyMetadata(part, ModelFor(part)).Where(property => names.Add(property.PropertyName)));
                if (properties.Count != previousCount && (positionalCount == 0 || part.SyntaxTree != record.SyntaxTree || part.Span != record.Span))
                {
                    contributingParts++;
                }
            }

            if (contributingParts < 2)
            {
                return properties;
            }

            return properties.Take(positionalCount).Concat(properties.Skip(positionalCount).OrderBy(property => property.Order ?? int.MaxValue))
                .Select((property, index) => property with { CreateParameterOrder = index })
                .OrderBy(property => property.Order ?? int.MaxValue);
        }

        private static IEnumerable<SerializablePropertyMetadata> GetClassPropertyMetadata(ClassDeclarationSyntax classDecl, SemanticModel model)
        {
            ImmutableArray<AttributeData> classAttrs = model.GetDeclaredSymbol(classDecl)?.GetAttributes() ?? [];
            foreach (PropertyDeclarationSyntax property in classDecl.Members.OfType<PropertyDeclarationSyntax>())
            {
                IPropertySymbol? propertySymbol = model.GetDeclaredSymbol(property);
                ITypeSymbol? typeSymbol = model.GetTypeInfo(property.Type).Type ?? model.GetSymbolInfo(property.Type).Symbol as ITypeSymbol;
                ImmutableArray<AttributeData> attrs = [.. propertySymbol?.GetAttributes() ?? [], .. classAttrs];
                yield return BuildPropertyMetadata(property.Identifier.Text, property.Type.ToString(), typeSymbol, attrs, false, propertySymbol);
            }
        }

        // A member answers the constructor parameter of its name, the case and the @ of a keyword name aside: `Fee` answers `fee`, `@event` answers `event`.
        private static bool Answers(SerializablePropertyMetadata property, IParameterSymbol parameter) =>
            string.Equals(Emitter.ToLocalPart(property.PropertyName), parameter.Name, StringComparison.OrdinalIgnoreCase);

        // The parameters of a constructor that no member answers.
        private static IEnumerable<IParameterSymbol> Unanswered(IMethodSymbol constructor, IReadOnlyList<SerializablePropertyMetadata> properties) =>
            constructor.Parameters.Where(parameter => !properties.Any(property => Answers(property, parameter)));

        // The constructor that Read of a [CborList], [CborConstr] or [CborMap] class calls with one argument for each member: of the instance constructors that take
        // as many, the one with the fewest parameters that no member answers. A record is read through its own parameters.
        private static IMethodSymbol? ReadConstructor(INamedTypeSymbol type, SerializationType serializationType, IReadOnlyList<SerializablePropertyMetadata> properties) =>
            properties.Count > 0 && serializationType is SerializationType.List or SerializationType.Constr or SerializationType.Map && type is { TypeKind: TypeKind.Class, IsRecord: false, IsAbstract: false }
                ? type.InstanceConstructors.Where(constructor => constructor.Parameters.Length == properties.Count)
                    .OrderBy(constructor => Unanswered(constructor, properties).Count()).FirstOrDefault()
                : null;

        // The parameters of the constructor Read calls that no member answers (CHCB018): Read cannot tell which value each one takes.
        public static IEnumerable<IParameterSymbol> UnansweredParameters(INamedTypeSymbol type, SerializationType serializationType, IReadOnlyList<SerializablePropertyMetadata> properties) =>
            ReadConstructor(type, serializationType, properties) is { } constructor ? Unanswered(constructor, properties) : [];

        // Read passes each member of a class to the constructor parameter of its name, whatever order the two are declared in, and Create takes the members
        // in that order too. A constructor with a parameter that no member answers (CHCB018) leaves the members in their order.
        private static IEnumerable<SerializablePropertyMetadata> InConstructorOrder(INamedTypeSymbol type, SerializationType serializationType, List<SerializablePropertyMetadata> properties) =>
            ReadConstructor(type, serializationType, properties) is { } constructor && !Unanswered(constructor, properties).Any()
                ? properties.Select(property => property with { CreateParameterOrder = constructor.Parameters.TakeWhile(parameter => !Answers(property, parameter)).Count() })
                : properties;

        private static IEnumerable<SerializablePropertyMetadata> GetRecordParameterMetadata(RecordDeclarationSyntax recordDecl, SemanticModel model)
        {
            bool isClass = !recordDecl.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword);
            string docs = isClass ? model.GetDeclaredSymbol(recordDecl)?.GetDocumentationCommentXml() ?? "" : "";
            foreach (ParameterSyntax param in recordDecl.ParameterList?.Parameters ?? [])
            {
                IParameterSymbol? paramSymbol = model.GetDeclaredSymbol(param);
                IPropertySymbol? propertySymbol = paramSymbol?.ContainingType?.GetMembers(paramSymbol.Name).OfType<IPropertySymbol>().FirstOrDefault();
                ImmutableArray<AttributeData> attrs = [.. paramSymbol?.GetAttributes() ?? [], .. propertySymbol?.GetAttributes() ?? []];
                ITypeSymbol? typeSymbol = param.Type is not null
                    ? (model.GetTypeInfo(param.Type).Type ?? model.GetSymbolInfo(param.Type).Symbol as ITypeSymbol)
                    : paramSymbol?.Type;
                string propertyType = param.Type!.ToString();
                yield return BuildPropertyMetadata(param.Identifier.Text, propertyType, typeSymbol, attrs, false, paramSymbol) with
                {
                    // Only the property the compiler makes: one declared by hand has its own syntax, and an attribute aimed at the property or its field needs the compiler's.
                    IsPositionalInit = isClass && propertySymbol is not null && propertySymbol.DeclaringSyntaxReferences.All(static reference => reference.GetSyntax() is ParameterSyntax)
                        && param.AttributeLists.All(static list => list.Target?.Identifier.IsKind(SyntaxKind.ParamKeyword) != false),
                    Summary = ParameterSummary(docs, param.Identifier.ValueText)
                };
            }
        }

        // The text of a record's <param> comment, on one line: what the compiler documents the positional property with.
        private static string? ParameterSummary(string docs, string name)
        {
            string open = $"<param name=\"{name}\">";
            int start = docs.IndexOf(open, StringComparison.Ordinal);
            int end = start < 0 ? -1 : docs.IndexOf("</param>", start, StringComparison.Ordinal);
            return end < 0 ? null : string.Join(" ", docs.Substring(start + open.Length, end - start - open.Length).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        private static IEnumerable<SerializablePropertyMetadata> GetRecordBodyPropertyMetadata(RecordDeclarationSyntax recordDecl, SemanticModel model)
        {
            bool isRecordStruct = recordDecl.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword);
            IAssemblySymbol assembly = model.Compilation.Assembly;
            INamedTypeSymbol? ledgerTextAttribute = assembly.GetTypeByMetadataName(CborSerializable) is not null
                ? assembly.GetTypeByMetadataName(CborLedgerText)
                : null;
            foreach (PropertyDeclarationSyntax prop in recordDecl.Members.OfType<PropertyDeclarationSyntax>())
            {
                IPropertySymbol? propertySymbol = model.GetDeclaredSymbol(prop);
                ImmutableArray<AttributeData> attrs = propertySymbol?.GetAttributes() ?? [];
                if (isRecordStruct ? (!prop.Modifiers.Any(SyntaxKind.PartialKeyword) || propertySymbol is not { IsPartialDefinition: true })
                    : FindAttr(attrs, CborOrderFullName) is null && FindAttr(attrs, CborPropertyFullName) is null)
                {
                    continue;
                }

                ITypeSymbol? typeSymbol = model.GetTypeInfo(prop.Type).Type ?? model.GetSymbolInfo(prop.Type).Symbol as ITypeSymbol ?? propertySymbol?.Type;
                bool isLedgerText = ledgerTextAttribute is not null && attrs.Any(
                    attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, ledgerTextAttribute));

                yield return BuildPropertyMetadata(prop.Identifier.Text, prop.Type.ToString(), typeSymbol, attrs, isLedgerText, propertySymbol);
            }
        }

        private static SerializablePropertyMetadata BuildPropertyMetadata(
            string propertyName, string propertyType, ITypeSymbol? typeSymbol,
            ImmutableArray<AttributeData> attrs, bool isLedgerText, ISymbol? hintSymbol)
        {
            GetCborPropertyKey(attrs, out string? stringKey, out int? intKey);
            return BuildPropertyMetadata(propertyName, propertyType, typeSymbol,
                FindAttr(attrs, CborNullableFullName) is not null,
                FindAttr(attrs, CborIndefiniteFullName) is not null,
                FindAttr(attrs, CborDefiniteFullName) is not null,
                GetIntArg(FindAttr(attrs, CborSizeFullName)), GetIntArg(FindAttr(attrs, CborOrderFullName)),
                stringKey, intKey, isLedgerText, hintSymbol);
        }

        private static SerializablePropertyMetadata BuildPropertyMetadata(
            string propertyName,
            string propertyType,
            ITypeSymbol? typeSymbol,
            bool isNullable,
            bool isIndefinite,
            bool isDefinite,
            int? size,
            int? order,
            string? stringKey,
            int? intKey,
            bool isLedgerText,
            ISymbol? hintSymbol)
        {
            bool isOpenGeneric = false;
            string propertyTypeFullName = "";
            string? typeofTypeFullName = null;
            bool isList = false;
            bool isMap = false;
            string? listItemType = null;
            string? listItemTypeFullName = null;
            bool isListItemTypeOpenGeneric = false;
            bool isMapKeyTypeOpenGeneric = false;
            bool isMapValueTypeOpenGeneric = false;
            string? mapKeyType = null;
            string? mapValueType = null;
            string? mapKeyTypeFullName = null;
            string? mapValueTypeFullName = null;
            bool isListItemTypeUnion = false;
            bool isMapKeyTypeUnion = false;
            bool isMapValueTypeUnion = false;
            CborListPropertyMetadata? cborList = null;
            CborMapPropertyMetadata? cborMap = null;
            bool isPairList = false;

            if (typeSymbol is not null)
            {
                isOpenGeneric = typeSymbol.TypeKind is TypeKind.TypeParameter;
                propertyTypeFullName = typeSymbol.ToDisplayString(NullableDisplayFormat);

                ITypeSymbol typeofTarget = typeSymbol is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableValue
                    ? nullableValue.TypeArguments[0]
                    : typeSymbol;
                typeofTypeFullName = StripOuterNullability(typeofTarget.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));

                if (IsMapType(typeSymbol, out ITypeSymbol? keyTypeSymbol, out ITypeSymbol? valueTypeSymbol))
                {
                    isMap = true;
                    if (keyTypeSymbol is not null)
                    {
                        mapKeyType = keyTypeSymbol.Name;
                        mapKeyTypeFullName = keyTypeSymbol.ToDisplayString(NullableDisplayFormat);
                        isMapKeyTypeOpenGeneric = HasTypeParameter(keyTypeSymbol);
                        isMapKeyTypeUnion = HasCborUnionAttribute(keyTypeSymbol);
                    }
                    if (valueTypeSymbol is not null)
                    {
                        mapValueType = valueTypeSymbol.Name;
                        mapValueTypeFullName = valueTypeSymbol.ToDisplayString(NullableDisplayFormat);
                        isMapValueTypeOpenGeneric = HasTypeParameter(valueTypeSymbol);
                        isMapValueTypeUnion = HasCborUnionAttribute(valueTypeSymbol);
                    }
                }
                else if (IsListType(typeSymbol, out ITypeSymbol? itemTypeSymbol))
                {
                    isList = true;
                    if (itemTypeSymbol is not null)
                    {
                        listItemType = itemTypeSymbol.Name;
                        listItemTypeFullName = itemTypeSymbol.ToDisplayString(NullableDisplayFormat);
                        isListItemTypeOpenGeneric = HasTypeParameter(itemTypeSymbol);
                        isListItemTypeUnion = HasCborUnionAttribute(itemTypeSymbol);
                    }
                }

                cborList = GetCborListProperty(typeSymbol);
                cborMap = cborList is null ? GetCborMapProperty(typeSymbol) : null;
                if (cborList is not null) { propertyTypeFullName = cborList.Type + (cborList.IsNullable ? "?" : ""); }
                else if (cborMap is not null) { propertyTypeFullName = cborMap.Type + (cborMap.IsNullable ? "?" : ""); }
                isPairList = IsPairList(typeSymbol, out _);
            }

            // A value-type member typed by the name of a primitive, such as UInt64, System.Int64 or Nullable<long>, is that primitive, as its keyword is; a reference type keeps its own name, whose `?` the full name here drops.
            propertyType = typeSymbol is { IsValueType: true } && Emitter.IsPrimitiveType(propertyTypeFullName) ? propertyTypeFullName : propertyType;

            SerializablePropertyMetadata propMetadata = new(
                propertyName, propertyType, propertyTypeFullName,
                isList, isMap, listItemType, listItemTypeFullName,
                isListItemTypeOpenGeneric, isMapKeyTypeOpenGeneric, isMapValueTypeOpenGeneric,
                mapKeyType, mapValueType, mapKeyTypeFullName, mapValueTypeFullName,
                isNullable, size, isIndefinite, isDefinite, order, stringKey, intKey, isOpenGeneric,
                isListItemTypeUnion, isMapKeyTypeUnion, isMapValueTypeUnion,
                cborList, isPairList, cborMap)
            {
                TypeofTypeFullName = typeofTypeFullName,
                IsLedgerText = isLedgerText,
                TypeSerialization = DeclaredSerialization(typeSymbol),
                IsUntaggedTuple = typeSymbol is not null && DeclaredSerialization(typeSymbol) == SerializationType.List && FindAttr(typeSymbol.GetAttributes(), CborTagFullName) is null,
                IsHash = HashSize(typeSymbol) != 0
            };

            return WithUnionHints(hintSymbol, typeSymbol, propMetadata);
        }

        private static bool HasTypeParameter(ITypeSymbol? symbol) =>
            symbol?.TypeKind == TypeKind.TypeParameter
            || (symbol is INamedTypeSymbol { IsGenericType: true } named && named.TypeArguments.Any(ta => ta.TypeKind == TypeKind.TypeParameter));

        public static bool HasCborUnionAttribute(ITypeSymbol typeSymbol)
        {
            ITypeSymbol? current = typeSymbol;
            while (current != null && current.SpecialType != SpecialType.System_Object)
            {
                if (FindAttr(current.GetAttributes(), CborUnionFullName) is not null)
                {
                    return true;
                }
                current = current.BaseType;
            }
            return false;
        }

        // A type of any kind keeps the bytes it was read from only while each serialized property it can set is a positional one the generated part declares,
        // whose init drops them. Any other setter, or an init a `with` reaches, could change a member unseen, so such a type keeps no bytes and writes its members as they are.
        private static bool KeepsReadBytes(INamedTypeSymbol typeSymbol, EquatableArray<SerializablePropertyMetadata> properties) =>
            properties.All(property => property.IsPositionalInit || !IsSettable(typeSymbol, Emitter.ToLocalPart(property.PropertyName)));

        // The nearest property of that name, the type's own or a base's, has a setter, or an init that a `with` reaches: on a record or a struct, not on a class.
        private static bool IsSettable(INamedTypeSymbol typeSymbol, string name)
        {
            for (INamedTypeSymbol? current = typeSymbol; current is not null; current = current.BaseType)
            {
                if (current.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault() is { } property)
                {
                    return property.SetMethod is { } setter && (!setter.IsInitOnly || typeSymbol.IsRecord || typeSymbol.IsValueType);
                }
            }

            return false;
        }

        // The nearest ConstrIndex property of the type or its bases: a base's virtual one is overridden, a settable one is assigned, a get-only one is left alone; none found is assigned, as before.
        private static ConstrIndexKind FindConstrIndexKind(INamedTypeSymbol typeSymbol)
        {
            for (INamedTypeSymbol? current = typeSymbol; current is not null; current = current.BaseType)
            {
                IPropertySymbol? property = current.GetMembers("ConstrIndex").OfType<IPropertySymbol>().FirstOrDefault(p => !p.IsStatic);
                if (property is null)
                {
                    continue;
                }

                if (!SymbolEqualityComparer.Default.Equals(current, typeSymbol) && (property.IsVirtual || property.IsAbstract || property.IsOverride) && !property.IsSealed)
                {
                    return ConstrIndexKind.Override;
                }

                return property.SetMethod is not null ? ConstrIndexKind.Assign : ConstrIndexKind.Constant;
            }

            return ConstrIndexKind.Assign;
        }

        // The size a type declares with [CborHash], or 0 when it has none or its declaration breaks CHCB008's rule; a nullable hash
        // answers as the hash. A hash is not also [CborSerializable] or [PlutusData]: one type has one codec.
        // For a type read from metadata, `partial` and `record struct` cannot be seen and are not checked.
        public static int HashSize(ITypeSymbol? type)
        {
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } wrapper)
            {
                type = wrapper.TypeArguments[0];
            }
            return type is INamedTypeSymbol { TypeKind: TypeKind.Struct, IsReadOnly: true, IsRecord: false, IsRefLikeType: false, IsGenericType: false, ContainingType: null, DeclaredAccessibility: Accessibility.Public } symbol
                && GetIntArg(FindAttr(symbol.GetAttributes(), CborHash)) is int size and >= 1 and <= 64
                && symbol.DeclaringSyntaxReferences.All(reference => ((TypeDeclarationSyntax)reference.GetSyntax()).Modifiers.Any(SyntaxKind.PartialKeyword))
                && !symbol.GetAttributes().Any(static attribute => attribute.AttributeClass?.ToDisplayString() is CborSerializable or PlutusData)
                    ? size : 0;
        }

        // The wire shape a type declares with its own attributes: a [CborSerializable] or [PlutusData] type that is not also a [CborHash]
        // (one type has one codec); null for any other, and for a nullable value type, which has no attributes of its own.
        private static SerializationType? DeclaredSerialization(ITypeSymbol? type)
        {
            ImmutableArray<AttributeData> attrs = type?.GetAttributes() ?? [];
            return (FindAttr(attrs, CborSerializable) is not null || FindAttr(attrs, PlutusData) is not null) && FindAttr(attrs, CborHash) is null
                ? ParseWireAttributes(attrs).SerializationType : null;
        }

        private static CborListPropertyMetadata? GetCborListProperty(ITypeSymbol? type)
        {
            bool nullable = false;
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } wrapper)
            {
                type = wrapper.TypeArguments[0];
                nullable = true;
            }
            return type is INamedTypeSymbol list && IsCborList(list) ? new(list.ToDisplayString(NullableDisplayFormat), nullable) : null;
        }

        private static CborMapPropertyMetadata? GetCborMapProperty(ITypeSymbol? type)
        {
            bool nullable = false;
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } wrapper)
            {
                type = wrapper.TypeArguments[0];
                nullable = true;
            }
            return type is INamedTypeSymbol map && IsCborMap(map) ? new(map.ToDisplayString(NullableDisplayFormat), nullable) : null;
        }

        private static bool IsCborList(INamedTypeSymbol type) => type is { Name: "CborList", Arity: 1 } &&
            type.ContainingNamespace.ToDisplayString() == "Chrysalis.Codec.Types";

        private static bool IsCborMap(INamedTypeSymbol type) => type is { Name: "CborMap", Arity: 2 } &&
            type.ContainingNamespace.ToDisplayString() == "Chrysalis.Codec.Types";

        private static void GetCborPropertyKey(ImmutableArray<AttributeData> attrs, out string? stringKey, out int? intKey)
        {
            stringKey = null;
            intKey = null;
            AttributeData? attribute = FindAttr(attrs, CborPropertyFullName);
            if (attribute?.ConstructorArguments.FirstOrDefault() is TypedConstant arg && arg.Kind == TypedConstantKind.Primitive)
            {
                if (arg.Value is int intValue) { intKey = intValue; }
                else if (arg.Value is string stringValue) { stringKey = stringValue; }
            }
        }

        private static SerializablePropertyMetadata WithUnionHints(ISymbol? symbol, ITypeSymbol? type, SerializablePropertyMetadata property)
        {
            if (symbol is null) { return property; }
            Dictionary<int, string> hints = [];
            Dictionary<int, int> lazyCases = [];
            ImmutableArray<ITypeSymbol> unionCases = type is INamedTypeSymbol union && SymbolEqualityComparer.Default.Equals(union.ContainingAssembly, symbol.ContainingAssembly)
                && union.GetAttributes().FirstOrDefault(static attr => attr.AttributeClass?.ToDisplayString() == CborUnionFullName) is { } unionAttr
                    ? LazyCaseTypes(union, unionAttr) : [];
            string? discriminant = null;
            foreach (AttributeData attr in symbol.GetAttributes())
            {
                if (attr.AttributeClass?.Name is not (CborUnionHint or CborUnionHintAttribute) || attr.ConstructorArguments.Length < 3) { continue; }
                if (attr.ConstructorArguments[0].Value is string name
                    && attr.ConstructorArguments[1].Value is int value
                    && attr.ConstructorArguments[2].Value is INamedTypeSymbol concreteType)
                {
                    hints[value] = concreteType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    lazyCases[value] = unionCases.IndexOf(concreteType, 0, SymbolEqualityComparer.Default) + 1;
                    // nameof(@class) gives "class": a keyword name gets back the @ that the member's name keeps from its declaration.
                    discriminant ??= SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;
                }
            }
            return hints.Count == 0 ? property : property with { UnionHints = new(hints), UnionHintDiscriminantProperty = discriminant, UnionHintLazyCases = new(hints.Keys.Select(key => lazyCases[key])) };
        }

        private static bool IsListType(ITypeSymbol? typeSymbol, out ITypeSymbol? itemType)
        {
            itemType = null;
            if (typeSymbol is IArrayTypeSymbol arrayType) { itemType = arrayType.ElementType; return true; }
            if (typeSymbol is INamedTypeSymbol namedType && namedType.SpecialType != SpecialType.System_String && !IsCborList(namedType) && !IsCborMap(namedType))
            {
                // The type itself counts: an interface is not among its own interfaces.
                foreach (INamedTypeSymbol iface in namedType.AllInterfaces.Prepend(namedType))
                {
                    if (iface.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IEnumerable<T>")
                    {
                        itemType = iface.TypeArguments[0];
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool IsPairList(ITypeSymbol? symbol, out INamedTypeSymbol? pair)
        {
            pair = null;
            if (symbol is not INamedTypeSymbol list || list.OriginalDefinition.ToDisplayString() != "System.Collections.Generic.List<T>"
                || list.TypeArguments[0] is not INamedTypeSymbol item
                || item.OriginalDefinition.ToDisplayString() != "System.Collections.Generic.KeyValuePair<TKey, TValue>")
            {
                return false;
            }
            pair = item;
            return true;
        }

        private static bool IsMapType(ITypeSymbol typeSymbol, out ITypeSymbol? keyType, out ITypeSymbol? valueType)
        {
            keyType = null;
            valueType = null;
            if (IsPairList(typeSymbol, out INamedTypeSymbol? pair))
            {
                keyType = pair!.TypeArguments[0];
                valueType = pair.TypeArguments[1];
                return true;
            }
            if (typeSymbol is INamedTypeSymbol namedType && !IsCborMap(namedType))
            {
                // The type itself counts: an interface is not among its own interfaces.
                foreach (INamedTypeSymbol iface in namedType.AllInterfaces.Prepend(namedType))
                {
                    if (iface.OriginalDefinition.ToDisplayString() is "System.Collections.Generic.IDictionary<TKey, TValue>" or "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>")
                    {
                        keyType = iface.TypeArguments[0];
                        valueType = iface.TypeArguments[1];
                        return true;
                    }
                }
            }
            return false;
        }

        private static (string path, string typeParams) GetFullNamespaceWithParentsAndTypeParams(INamedTypeSymbol symbol)
        {
            if (symbol.ContainingType != null)
            {
                string containerName = symbol.ContainingType.ToDisplayString();
                string parentTypeParams = symbol.ContainingType.TypeParameters.Length > 0
                    ? "<" + string.Join(", ", symbol.ContainingType.TypeParameters.Select(tp => tp.Name)) + ">"
                    : "";
                return (containerName, parentTypeParams);
            }
            return (DisplayNamespace(symbol.ContainingNamespace), "");
        }

        private static string DisplayNamespace(INamespaceSymbol symbol) => symbol.IsGlobalNamespace ? "" : symbol.ToDisplayString();
    }
}
