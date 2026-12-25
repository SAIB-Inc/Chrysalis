using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Chrysalis.Codec.CodeGen;

/// <summary>
/// Incremental source generator that emits CBOR serializers and metadata
/// for types annotated with <c>[CborSerializable]</c>.
/// </summary>
[Generator]
public sealed partial class CborSerializerCodeGen : IIncrementalGenerator
{
    /// <summary>
    /// Registers syntax and compilation providers for incremental code generation.
    /// </summary>
    /// <param name="context">The generator initialization context.</param>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<Candidate> serializable = FindCandidates(context, Parser.CborSerializable);
        IncrementalValuesProvider<Candidate> plutus = FindCandidates(context, Parser.PlutusData);
        IncrementalValuesProvider<Candidate> candidates = serializable.Collect().Combine(plutus.Collect())
            .SelectMany(static (inputs, _) => inputs.Left.AddRange(inputs.Right));

        IncrementalValueProvider<EquatableArray<SerializableTypeMetadata>> joined = candidates
            .Select(static (candidate, _) => candidate.Type).Collect().Select(static (types, _) => JoinCases(types));

        // [CborHash(n)] types: one template each (HashEmitter), registered with the codec cache beside the serializable types.
        IncrementalValuesProvider<HashCandidate> hashes = context.SyntaxProvider.ForAttributeWithMetadataName(Parser.CborHash,
            static (node, _) => node is TypeDeclarationSyntax, static (syntax, _) => ParseHash(syntax));
        IncrementalValueProvider<EquatableArray<HashModel>> hashModels = hashes.Where(static hash => hash.IsValid)
            .Select(static (hash, _) => hash.Model).Collect().Select(static (models, _) => new EquatableArray<HashModel>(models));

        IncrementalValuesProvider<Emitter.GeneratedType> sources = joined
            .SelectMany(static (types, _) => CreateEmissionInputs(types))
            .Select(static (input, _) => Emitter.Generate(input.Metadata, input.ShapeDependencies.Count == 0 ? null
                : input.ShapeDependencies.ToImmutableDictionary(model => NormalizeTypeName(model.FullyQualifiedName), StringComparer.Ordinal)))
            .WithTrackingName("CborSources");
        context.RegisterSourceOutput(sources, static (output, source) => source.AddSources(output));

        context.RegisterSourceOutput(hashes, static (output, hash) =>
        {
            if (hash.IsValid)
            {
                output.AddSource($"{hash.Model.FullName}.Hash.g.cs", HashEmitter.Emit(hash.Model));
            }
            else
            {
                output.ReportDiagnostic(Diagnostic.Create(InvalidHashDeclaration, Location.Create(hash.Path, hash.Span, hash.LineSpan), hash.Model.Name));
            }
        });

        IncrementalValueProvider<EquatableArray<ClosedGenericCandidate>> closedGenerics = FindClosedGenericRegistrations(context)
            .Collect().Select(static (items, _) => new EquatableArray<ClosedGenericCandidate>(items));
        IncrementalValueProvider<EquatableArray<RegistrationEntry>> registrations = closedGenerics.Combine(joined).Combine(hashModels)
            .Select(static (input, _) => BuildRegistrations(input.Left.Right, input.Left.Left, input.Right)).WithTrackingName("CborRegistration");
        context.RegisterSourceOutput(registrations, static (output, entries) =>
            Emitter.EmitRegistrationSource(output, "ChrysalisCborTypeRegistration.g.cs", "ChrysalisCborTypeRegistration", entries));

        // A diagnostic must use the current compilation's tree, even when its source text output is cached.
        IncrementalValueProvider<ImmutableArray<(string FullyQualifiedName, Location? UnionLocation)>> locations = candidates.Where(static candidate => candidate.UnionLocation is not null)
            .Select(static (candidate, _) => (candidate.Type.Metadata.FullyQualifiedName, candidate.UnionLocation))
            .Collect();
        context.RegisterSourceOutput(sources.Where(static source => source.Diagnostic is not null).Combine(locations),
            static (output, input) => input.Left.ReportDiagnostic(output,
                input.Right.FirstOrDefault(location => location.FullyQualifiedName == input.Left.TypeName).UnionLocation));

        // A Plutus data field whose byte strings sit inside a generic type is written without chunks.
        context.RegisterSourceOutput(candidates.Where(static candidate => candidate.UnchunkedBytes.Count > 0), static (output, candidate) =>
        {
            foreach ((Location location, string field) in candidate.UnchunkedBytes)
            {
                output.ReportDiagnostic(Diagnostic.Create(UnchunkedPlutusBytes, location, field));
            }
        });

        // A declaration the generator would have to reorder is refused, not written in a different order from the one its attributes state.
        context.RegisterSourceOutput(candidates.Where(static candidate => candidate.OutOfOrder is not null), static (output, candidate) =>
        {
            OrderInversion inversion = candidate.OutOfOrder!;
            output.ReportDiagnostic(Diagnostic.Create(OutOfOrderFields, inversion.Location, inversion.Field, candidate.Type.Metadata.FullyQualifiedName,
                inversion.Order, inversion.Previous, inversion.PreviousOrder));
        });

        // A constructor field that Plutus data cannot hold is refused: one that can be null (no leaf), or one that writes a bool, text or floating-point leaf.
        context.RegisterSourceOutput(candidates.Where(static candidate => candidate.NonPlutusFields.Count > 0), static (output, candidate) =>
        {
            foreach ((Location location, string field, string? leaf) in candidate.NonPlutusFields)
            {
                output.ReportDiagnostic(leaf is null
                    ? Diagnostic.Create(NullableConstrField, location, field, candidate.Type.Metadata.FullyQualifiedName)
                    : Diagnostic.Create(NonPlutusConstrField, location, field, candidate.Type.Metadata.FullyQualifiedName, leaf));
            }
        });

        // A constructor without an index whose fields are not one list is refused, not written as a tag followed by bare fields.
        context.RegisterSourceOutput(candidates.Where(static candidate => candidate.LooseFields is not null), static (output, candidate) =>
            output.ReportDiagnostic(Diagnostic.Create(LooseConstrFields, candidate.LooseFields, candidate.Type.Metadata.FullyQualifiedName)));
        // A declaration the generated code would read wrong, found while it is parsed (Candidate.Refusals), is refused where it was found.
        context.RegisterSourceOutput(candidates.Where(static candidate => candidate.Refusals.Count > 0), static (output, candidate) =>
        {
            foreach (Diagnostic refusal in candidate.Refusals)
            {
                output.ReportDiagnostic(refusal);
            }
        });

        // A member the generator leaves out, a [CborDefinite] size that is not the member count and a map member without its key are told at the member or the type.
        context.RegisterSourceOutput(candidates.Where(static candidate => candidate.Diagnostics.Count > 0), static (output, candidate) =>
        {
            foreach (Diagnostic diagnostic in candidate.Diagnostics)
            {
                output.ReportDiagnostic(diagnostic);
            }
        });
    }

    /// <summary>
    /// Normalizes a fully-qualified type name for registry keys and lookups by stripping the
    /// <c>global::</c> prefix, nullable annotations, and surrounding whitespace.
    /// </summary>
    internal static string NormalizeTypeName(string fullyQualifiedName) =>
        fullyQualifiedName.Replace("global::", "").Replace("?", "").Trim();

    private static IncrementalValuesProvider<Candidate> FindCandidates(IncrementalGeneratorInitializationContext context, string attribute) =>
        context.SyntaxProvider.ForAttributeWithMetadataName(attribute,
                static (node, _) => node is TypeDeclarationSyntax,
                (syntax, token) => ParseCandidate(syntax, attribute, token))
            .Where(static candidate => candidate is not null)
            .Select(static (candidate, _) => candidate!);

    private static Candidate? ParseCandidate(GeneratorAttributeSyntaxContext context, string marker, CancellationToken token)
    {
        TypeDeclarationSyntax declaration = (TypeDeclarationSyntax)context.TargetNode;
        INamedTypeSymbol symbol = (INamedTypeSymbol)context.TargetSymbol;
        // Each provider sees a declaration, but all markers and the payload belong to the symbol.
        (string? Name, SyntaxReference Syntax)[] markers = [.. symbol.GetAttributes()
            .Where(attribute => attribute.ApplicationSyntaxReference is not null)
            .Select(attribute => (Name: attribute.AttributeClass?.ToDisplayString(), Syntax: attribute.ApplicationSyntaxReference!))
            .Where(attribute => attribute.Name is Parser.CborSerializable or Parser.PlutusData)
            .OrderBy(attribute => attribute.Syntax.SyntaxTree.FilePath, StringComparer.Ordinal)
            .ThenBy(attribute => attribute.Syntax.Span.Start)
            .ThenBy(attribute => attribute.Name, StringComparer.Ordinal)];
        if (markers.Length == 0 || markers[0].Name != marker || markers[0].Syntax.SyntaxTree != declaration.SyntaxTree
            || !declaration.Span.Contains(markers[0].Syntax.Span))
        {
            return null;
        }

        TypeDeclarationSyntax[] parts = symbol.DeclaringSyntaxReferences.Length == 1 ? [declaration] :
            [.. symbol.DeclaringSyntaxReferences.OrderBy(reference => reference.SyntaxTree.FilePath, StringComparer.Ordinal)
                .ThenBy(reference => reference.Span.Start).Select(reference => (TypeDeclarationSyntax)reference.GetSyntax(token))];
        TypeDeclarationSyntax payload = parts.OfType<RecordDeclarationSyntax>().FirstOrDefault(part => part.ParameterList is not null) ?? declaration;
        Compilation compilation = context.SemanticModel.Compilation;
        SemanticModel model = payload.SyntaxTree == declaration.SyntaxTree ? context.SemanticModel : compilation.GetSemanticModel(payload.SyntaxTree);
        SerializableTypeMetadata metadata = Parser.ParseSerializableType(payload, symbol, model, parts);

        ImmutableArray<AttributeData> symbolAttrs = symbol.GetAttributes();
        AttributeData? cborUnionAttr = symbolAttrs.FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == Parser.CborUnionFullName);
        bool isUnion = cborUnionAttr is not null || metadata.SerializationType == SerializationType.Union;

        if (symbol.TypeKind == TypeKind.Struct && cborUnionAttr is not null)
        {
            bool isUnionDeclaration = parts.All(static part => part is UnionDeclarationSyntax);
            ImmutableArray<ITypeSymbol> lazyCases = LazyCaseTypes(symbol, cborUnionAttr);
            bool isLazy = !lazyCases.IsEmpty;
            bool implementsICborType = symbol.AllInterfaces.Any(i => i.ToDisplayString() == Parser.ICborTypeFullName);
            bool hasConflict = symbolAttrs.Any(a => a.AttributeClass?.ToDisplayString() is
                Parser.CborMapFullName or Parser.CborListFullName or Parser.CborConstrFullName or Parser.PlutusData);
            bool allPartial = parts.All(p => p.Modifiers.Any(SyntaxKind.PartialKeyword));
            bool validDecl = symbol.IsReadOnly && !symbol.IsRecord && !symbol.IsRefLikeType
                && symbol.ContainingType is null && symbol.DeclaredAccessibility == Accessibility.Public
                && allPartial && (isUnionDeclaration || isLazy) && implementsICborType && !hasConflict;
            if (!validDecl)
            {
                metadata = metadata with { UnionError = InvalidOfficialUnionDeclaration };
            }
            else if (!TryParseStructUnionCases(symbol, compilation, isLazy ? lazyCases : symbol.UnionCaseTypes,
                out DiagnosticDescriptor? caseError, out string? caseErrorDetail, out EquatableArray<StructUnionCaseRef> caseRefs))
            {
                metadata = metadata with { UnionError = caseError, UnionErrorDetail = caseErrorDetail };
            }
            else if (isLazy && LazyRefusal(symbol, lazyCases, caseRefs, compilation) is { } refusal)
            {
                metadata = metadata with { UnionError = InvalidLazyUnion, UnionErrorDetail = refusal };
            }
            else
            {
                metadata = metadata with
                {
                    StructUnionCases = caseRefs,
                    IsLazyUnion = isLazy,
                    UnionReader = GetUnionReaderKind(symbol, compilation)
                };
            }
        }
        else if (isUnion)
        {
            metadata = metadata with { UnionReader = GetUnionReaderKind(symbol, compilation) };
        }

        // A type of two members or more with no shape attribute has no wire form: it is refused, not handed to the emitter of a one-member wrapper.
        if (metadata is { SerializationType: SerializationType.Container, Properties.Count: > 1 })
        {
            metadata = metadata with { UnionError = ShapelessMembers };
        }

        // A record struct parameter without a partial property of its name gets a property from the compiler, which the generator cannot implement:
        // it is refused at the parameter list, not left to fail in the generated code.
        ParameterListSyntax? recordStructParameters = null;
        if (!isUnion && symbol is { IsRecord: true, TypeKind: TypeKind.Struct }
            && payload is RecordDeclarationSyntax { ParameterList: { } parameters }
            && parameters.Parameters.Any(parameter => !symbol.GetMembers(parameter.Identifier.ValueText).OfType<IPropertySymbol>().Any(static property => property.IsPartialDefinition)))
        {
            recordStructParameters = parameters;
            metadata = metadata with { UnionError = RecordStructParameters };
        }

        bool skipSerialization = metadata.SerializationType == SerializationType.Container && metadata.Properties.Count == 0;
        metadata = metadata with
        {
            HasSerializableReadWrite = !skipSerialization || HasPublicStaticReadWrite(symbol, compilation) || Emitter.IsBuiltInCollectionGeneric(metadata.FullyQualifiedName),
            IsAccessibleConcrete = !symbol.IsGenericType && IsAccessibleFromModuleInitializer(symbol, compilation),
            GlobalFullyQualifiedName = symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            OriginalDefinitionKey = SymbolKey(symbol)
        };

        ClosedCases? closedCases = null;
        if (isUnion && symbol is { TypeKind: TypeKind.Class, IsClosed: true })
        {
            ClosedDerivedTypeInfo info = symbol.GetClosedDerivedTypeInfo(token);
            closedCases = new(info.IsComplete, new(info.ClosedDerivedTypes.Cast<INamedTypeSymbol>().Select(SymbolKey)
                .Distinct(StringComparer.Ordinal).OrderBy(static key => key, StringComparer.Ordinal)));
        }

        ParsedType parsed = new(metadata, SymbolKey(symbol), declaration.SyntaxTree.FilePath, declaration.SpanStart,
            new(ContainerKeys(symbol)), new(AncestorDefinitions(symbol)
                .Where(ancestor => SymbolEqualityComparer.Default.Equals(ancestor.ContainingAssembly, symbol.ContainingAssembly))
                .Select(SymbolKey)), closedCases);
        IEnumerable<SerializablePropertyMetadata> unchunked = metadata.UnionError is null && metadata.SerializationType == SerializationType.Constr
            ? metadata.Properties.Where(Parser.HidesUnchunkedBytes)
            : [];
        // A constructor field that Plutus data cannot hold: one that writes a leaf Plutus data has no form for, nullable or not, so that CHCB012 offers CborOption<T> only where it holds the field, or one that can be null (Leaf null).
        IEnumerable<(SerializablePropertyMetadata Property, string? Leaf)> nonPlutus = metadata.UnionError is null && metadata.SerializationType == SerializationType.Constr
            ? metadata.Properties.Select(static property => (Property: property, Leaf: NonPlutusLeaf(property)))
                .Where(static field => !field.Property.IsRequired || field.Leaf is not null)
            : [];
        // A constructor without an index writes its fields right after the tag: only one list field, which is then the array of fields, makes Plutus data.
        Location? looseFields = metadata.UnionError is null && Emitter.HasRuntimeConstrIndex(metadata)
            && !(metadata.Properties.Count == 1 && Parser.HoldsConstrFields(metadata.Properties[0])) ? declaration.Identifier.GetLocation() : null;
        Location? unionLocation = (isUnion || metadata.UnionError is not null) ? recordStructParameters?.GetLocation() ?? declaration.Identifier.GetLocation() : null;
        // A settable property the generator neither writes nor reads is told at the property, or at the type for one it inherits; a [CborList], [CborMap]
        // or [CborConstr] record or struct that declares settable properties but writes no field would lose them, and one error at its name names them instead.
        // A type that only inherits one, such as an empty case under a union base with a helper property, has no field of its own to lose and keeps the warning.
        // A class takes every property it declares as a member, a record only its fields and a plain struct none: the last two may leave out their own.
        bool includeOwn = symbol.IsRecord || symbol.IsValueType;
        IPropertySymbol[] leftOutMembers = metadata.UnionError is null && !isUnion && !skipSerialization
            ? [.. Parser.LeftOutMembers(symbol, includeOwn, metadata.Properties, compilation)]
            : [];
        IEnumerable<Diagnostic> leftOut = leftOutMembers.Any(property => SymbolEqualityComparer.Default.Equals(property.ContainingType, symbol))
            && metadata is { Properties.Count: 0, SerializationType: SerializationType.List or SerializationType.Map or SerializationType.Constr }
            ? [Diagnostic.Create(UnwrittenRecord, declaration.Identifier.GetLocation(), metadata.FullyQualifiedName, string.Join(", ", leftOutMembers.Select(property =>
                SymbolEqualityComparer.Default.Equals(property.ContainingType, symbol) ? $"'{property.Name}'" : $"'{property.Name}' (inherited from '{property.ContainingType.ToDisplayString()}')")))]
            : leftOutMembers.Select(property => SymbolEqualityComparer.Default.Equals(property.ContainingType, symbol)
                ? Diagnostic.Create(LeftOutMember, property.Locations.FirstOrDefault(), property.Name, metadata.FullyQualifiedName, "")
                : Diagnostic.Create(LeftOutMember, declaration.Identifier.GetLocation(), property.Name, metadata.FullyQualifiedName,
                    $" (inherited from '{property.ContainingType.ToDisplayString()}')"));
        // A [CborDefinite] size on a type with members is their count, or a list's header would not match the members written after it.
        IEnumerable<Diagnostic> wrongSize = metadata is { UnionError: null, DefiniteSize: { } size, Properties.Count: > 0 } && !isUnion && size != metadata.Properties.Count
            ? [Diagnostic.Create(WrongDefiniteSize, declaration.Identifier.GetLocation(), metadata.FullyQualifiedName, size, metadata.Properties.Count)]
            : [];
        // A map is keyed by integers or by strings as its first member is: a member without a key of that kind would be written under the
        // empty string, a key the type never declares, or under no integer at all, which the generated code cannot build.
        bool intKeyed = Emitter.IsIntKeyed(metadata);
        IEnumerable<Diagnostic> unkeyed = metadata is { UnionError: null, SerializationType: SerializationType.Map, Properties.Count: > 0 }
            ? metadata.Properties.Where(property => intKeyed ? property.PropertyKeyInt is null : property.PropertyKeyString is null)
                .Select(property => Diagnostic.Create(UnkeyedMapMember, symbol.GetMembers(Emitter.ToLocalPart(property.PropertyName)).FirstOrDefault()?.Locations.FirstOrDefault() ?? declaration.Identifier.GetLocation(),
                    property.PropertyName, metadata.FullyQualifiedName, intKeyed ? "integer" : "string"))
            : [];
        // The first member the parser's stable sort would move: its order is below the one of the member before it, and a member without [CborOrder] sorts last.
        OrderInversion? outOfOrder = metadata.Properties.Zip(metadata.Properties.Skip(1), static (previous, property) => (Previous: previous, Property: property))
            .Where(static pair => (pair.Property.Order ?? int.MaxValue) < (pair.Previous.Order ?? int.MaxValue))
            .Select(pair => new OrderInversion(symbol.GetMembers(Emitter.ToLocalPart(pair.Property.PropertyName.Trim())).FirstOrDefault()?.Locations.FirstOrDefault() ?? declaration.Identifier.GetLocation(),
                pair.Property.PropertyName.Trim(), pair.Property.Order!.Value, pair.Previous.PropertyName.Trim(),
                pair.Previous.Order is { } order ? $"[CborOrder({order})]" : "no [CborOrder]"))
            .FirstOrDefault();
        // A validator the generated code does not run is refused at the type's name.
        IEnumerable<Diagnostic> refusals = metadata.RefusedValidators.Select(refused =>
            Diagnostic.Create(refused.Rule, declaration.Identifier.GetLocation(), refused.Validator, refused.Detail, metadata.FullyQualifiedName));
        // A [CborList] [CborIndex(n)] type writes and reads its first member as the index: one that cannot hold it is refused at that member.
        if (metadata.UnionError is null && metadata.SerializationType == SerializationType.List && metadata.CborIndex is >= 0 && Emitter.IndexMember(metadata) is null)
        {
            SerializablePropertyMetadata? first = metadata.Properties.Count > 0 ? metadata.Properties[0] : null;
            refusals = refusals.Append(Diagnostic.Create(UnheldListIndex,
                (first is null ? null : symbol.GetMembers(Emitter.ToLocalPart(first.PropertyName)).FirstOrDefault()?.Locations.FirstOrDefault()) ?? declaration.Identifier.GetLocation(),
                metadata.FullyQualifiedName, metadata.CborIndex, first is null ? "it has no member" : $"'{first.PropertyName}' is {first.PropertyTypeFullName}"));
        }
        // A union is written and read by its cases, so a [CborTag] of its own would be neither written nor asked for: it is refused at the union's name.
        if (isUnion && metadata is { UnionError: null, CborTag: { } tag })
        {
            refusals = refusals.Append(Diagnostic.Create(TaggedUnion, declaration.Identifier.GetLocation(), metadata.FullyQualifiedName, tag));
        }
        // Of two shape attributes one would give the wire form and the other be dropped without a word: the type is refused at its name.
        // An index-less [CborConstr] beside [CborUnion], as the blueprint generator writes it, is no second shape.
        if (metadata.UnionError is null && symbolAttrs.Count(attribute => attribute.AttributeClass?.ToDisplayString() is Parser.CborMapFullName or Parser.CborListFullName
            or Parser.CborUnionFullName or Parser.PlutusData || (attribute.AttributeClass?.ToDisplayString() == Parser.CborConstrFullName && (cborUnionAttr is null || !attribute.ConstructorArguments.IsEmpty))) > 1)
        {
            refusals = refusals.Append(Diagnostic.Create(SecondShape, declaration.Identifier.GetLocation(), metadata.FullyQualifiedName));
        }
        // A [CborList], [CborConstr] or [CborMap] class is read through its constructor, each member passed to the parameter of its name: a parameter that no member answers is refused there.
        refusals = refusals.Concat(Parser.UnansweredParameters(symbol, metadata.SerializationType, metadata.Properties).Select(parameter =>
            Diagnostic.Create(UnansweredParameter, parameter.Locations.FirstOrDefault() ?? declaration.Identifier.GetLocation(), parameter.Name, metadata.FullyQualifiedName)));
        // A type whose members come from more than one part would take them in the order of its files: a member without [CborOrder] is refused there,
        // a positional record's parameters too, since a parameter without one sorts behind a member that has one and two values would change places without a word.
        if (metadata.UnionError is null && !isUnion && parts.Length > 1)
        {
            (SerializablePropertyMetadata Property, Location? Location)[] members = [.. metadata.Properties.Select(property =>
                (property, symbol.GetMembers(Emitter.ToLocalPart(property.PropertyName)).FirstOrDefault()?.Locations.FirstOrDefault()))];
            if (parts.Count(part => members.Any(member => member.Location is { } location && location.SourceTree == part.SyntaxTree && part.Span.Contains(location.SourceSpan))) > 1)
            {
                refusals = refusals.Concat(members.Where(static member => member.Property.Order is null)
                    .Select(member => Diagnostic.Create(UnorderedPartMember, member.Location ?? declaration.Identifier.GetLocation(), member.Property.PropertyName, metadata.FullyQualifiedName)));
                // Two members of one [CborOrder] number would stand where they are declared: the second is refused there.
                refusals = refusals.Concat(members.Where(static member => member.Property.Order is not null).GroupBy(static member => member.Property.Order)
                    .SelectMany(group => group.Skip(1).Select(member => Diagnostic.Create(SharedPartOrder, member.Location ?? declaration.Identifier.GetLocation(),
                        member.Property.PropertyName, metadata.FullyQualifiedName, group.Key, group.First().Property.PropertyName))));
            }
        }
        // A map reads each key into one member: a member whose key a member before it already has would be a second case of one switch, and is refused there.
        if (metadata is { UnionError: null, SerializationType: SerializationType.Map })
        {
            refusals = refusals.Concat(metadata.Properties
                .GroupBy(property => intKeyed ? property.PropertyKeyInt?.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : property.PropertyKeyString is { } key ? $"\"{Emitter.EscapeStringLiteral(key)}\"" : null)
                .Where(static group => group.Key is not null)
                .SelectMany(group => group.Skip(1).Select(property => Diagnostic.Create(SharedMapKey,
                    symbol.GetMembers(Emitter.ToLocalPart(property.PropertyName)).FirstOrDefault()?.Locations.FirstOrDefault() ?? declaration.Identifier.GetLocation(),
                    property.PropertyName, metadata.FullyQualifiedName, group.Key, group.First().PropertyName))));
        }
        // An eager list or constructor reads its members in order, and a member read through its [CborUnionHint] switches on its discriminant:
        // a hinted member before its discriminant would use it before it is declared, and is refused there.
        if (metadata is { UnionError: null, IsRecordStruct: false, SerializationType: SerializationType.List or SerializationType.Constr })
        {
            refusals = refusals.Concat(metadata.Properties
                .Where((property, index) => property is { UnionHintDiscriminantProperty: { } discriminant, IsList: false, IsMap: false, IsOpenGeneric: false }
                    && !Emitter.IsPrimitiveType(property.PropertyType.Replace("?", "")) && metadata.Properties.Skip(index + 1).Any(later => later.PropertyName == discriminant))
                .Select(property => Diagnostic.Create(EarlyUnionHint, symbol.GetMembers(Emitter.ToLocalPart(property.PropertyName)).FirstOrDefault()?.Locations.FirstOrDefault() ?? declaration.Identifier.GetLocation(),
                    property.PropertyName, metadata.FullyQualifiedName, property.UnionHintDiscriminantProperty)));
        }
        return new(parsed, unionLocation, new(unchunked.Select(property =>
            (symbol.GetMembers(Emitter.ToLocalPart(property.PropertyName)).FirstOrDefault()?.Locations.FirstOrDefault() ?? declaration.Identifier.GetLocation(), property.PropertyName))), outOfOrder,
            new(nonPlutus.Select(field => (symbol.GetMembers(Emitter.ToLocalPart(field.Property.PropertyName)).FirstOrDefault()?.Locations.FirstOrDefault() ?? declaration.Identifier.GetLocation(),
                field.Property.PropertyName, field.Leaf))), looseFields, new(refusals), new(leftOut.Concat(wrongSize).Concat(unkeyed)));
    }

    // The first leaf a constructor field writes (as the field, a list item, a map key or a map value, or inside a type argument of any of them,
    // as in CborOption<string> or CborList<bool>) that Plutus data has no form for: a bool, string, float, double or decimal; null when there is none.
    private static string? NonPlutusLeaf(SerializablePropertyMetadata property) =>
        new[] { property.PropertyTypeFullName, property.ListItemTypeFullName, property.MapKeyTypeFullName, property.MapValueTypeFullName }
            .SelectMany(static type => type?.Split(TypeNameSeparators, StringSplitOptions.RemoveEmptyEntries) ?? [])
            .FirstOrDefault(static type => type is "bool" or "string" or "float" or "double" or "decimal");

    // What a type's display name splits at into the names it is made of: the brackets of type arguments and arrays, the commas between arguments, and nullable marks.
    private static readonly char[] TypeNameSeparators = ['<', '>', ',', ' ', '?', '[', ']'];

    private static HashCandidate ParseHash(GeneratorAttributeSyntaxContext context)
    {
        TypeDeclarationSyntax declaration = (TypeDeclarationSyntax)context.TargetNode;
        INamedTypeSymbol symbol = (INamedTypeSymbol)context.TargetSymbol;
        string? ns = symbol.ContainingNamespace.IsGlobalNamespace ? null : symbol.ContainingNamespace.ToDisplayString();
        HashModel model = new(ns, symbol.Name, Parser.HashSize(symbol));
        if (model.Size != 0)
        {
            return new(model, true, "", default, default);
        }

        Location location = declaration.Identifier.GetLocation();
        return new(model, false, location.GetLineSpan().Path, location.SourceSpan, location.GetLineSpan().Span);
    }

    private static IncrementalValuesProvider<ClosedGenericCandidate> FindClosedGenericRegistrations(IncrementalGeneratorInitializationContext context) =>
        context.SyntaxProvider.CreateSyntaxProvider(static (node, _) => node is GenericNameSyntax, ParseClosedGeneric)
            .Where(static c => c is not null).Select(static (c, _) => c!);

    private static ClosedGenericCandidate? ParseClosedGeneric(GeneratorSyntaxContext context, CancellationToken token)
    {
        GenericNameSyntax genericName = (GenericNameSyntax)context.Node;
        SemanticModel model = context.SemanticModel;
        SymbolInfo info = model.GetSymbolInfo(genericName, token);
        INamedTypeSymbol? named = info.Symbol as INamedTypeSymbol ?? (info.Symbol is IMethodSymbol ? null : model.GetTypeInfo(genericName, token).Type as INamedTypeSymbol);
        if (named is null || !named.IsGenericType || named.IsUnboundGenericType) { return null; }

        INamedTypeSymbol orig = named.OriginalDefinition;
        if (!orig.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() is Parser.CborSerializable or Parser.PlutusData)) { return null; }
        Compilation compilation = model.Compilation;
        if (!IsAccessibleFromModuleInitializer(named, compilation)) { return null; }

        bool isLocal = SymbolEqualityComparer.Default.Equals(orig.ContainingAssembly, compilation.Assembly);
        if (!isLocal && !HasPublicStaticReadWrite(named, compilation)) { return null; }

        return new ClosedGenericCandidate(new RegistrationEntry(named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), named.IsValueType), isLocal ? SymbolKey(orig) : null);
    }

    private static bool IsAssemblyGloballyAccessible(IAssemblySymbol assembly, Compilation compilation) =>
        SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly) || compilation.GetMetadataReference(assembly) is not { } mr
        || mr.Properties.Aliases.IsDefaultOrEmpty || mr.Properties.Aliases.Contains(MetadataReferenceProperties.GlobalAlias);

    private static bool IsAccessibleFromModuleInitializer(ITypeSymbol type, Compilation compilation)
    {
        if (type is IArrayTypeSymbol array) { return IsAccessibleFromModuleInitializer(array.ElementType, compilation); }
        if (type is not INamedTypeSymbol named || named.TypeKind == TypeKind.Error || named.IsAnonymousType || named.IsUnboundGenericType
            || named.IsFileLocal || named.IsRefLikeType || !IsAssemblyGloballyAccessible(named.ContainingAssembly, compilation)
            || named.GetAttributes().Any(static a => a.AttributeClass is { Name: "ObsoleteAttribute", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } }))
        { return false; }

        if (named.DeclaredAccessibility != Accessibility.Public && !(named.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal
            && (SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, compilation.Assembly) || named.ContainingAssembly.GivesAccessTo(compilation.Assembly))))
        { return false; }

        if (named.ContainingType is { } containing && !IsAccessibleFromModuleInitializer(containing, compilation)) { return false; }
        for (int i = 0; i < named.TypeArguments.Length; i++)
        {
            ITypeSymbol arg = named.TypeArguments[i];
            if (!IsAccessibleFromModuleInitializer(arg, compilation)) { return false; }
            if (i < named.TypeParameters.Length && named.TypeParameters[i].HasNotNullConstraint
                && (arg is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } || arg.NullableAnnotation == NullableAnnotation.Annotated))
            { return false; }
        }
        return true;
    }

    private static bool LacksUsableCodec(SerializableTypeMetadata model) =>
        model.UnionError is not null || model.UnionReader == UnionReaderKind.Invalid || !model.HasSerializableReadWrite;

    private static EquatableArray<RegistrationEntry> BuildRegistrations(EquatableArray<SerializableTypeMetadata> models, EquatableArray<ClosedGenericCandidate> closedGenerics, EquatableArray<HashModel> hashes)
    {
        HashSet<string> validLocalGenerics = [with(StringComparer.Ordinal)];
        Dictionary<string, RegistrationEntry> entries = [with(StringComparer.Ordinal)];
        foreach (SerializableTypeMetadata m in models)
        {
            if (LacksUsableCodec(m)) { continue; }
            if (m.IsOpenGenericType) { if (m.OriginalDefinitionKey is not null) { _ = validLocalGenerics.Add(m.OriginalDefinitionKey); } }
            else if (m.IsAccessibleConcrete && m.GlobalFullyQualifiedName is not null) { entries[m.GlobalFullyQualifiedName] = new RegistrationEntry(m.GlobalFullyQualifiedName, m.IsValueType); }
        }
        foreach (ClosedGenericCandidate c in closedGenerics)
        {
            if (c.LocalDefinitionKey is null || validLocalGenerics.Contains(c.LocalDefinitionKey)) { entries[c.Entry.FullyQualifiedName] = c.Entry; }
        }
        foreach (HashModel hash in hashes) { entries[hash.GlobalName] = new RegistrationEntry(hash.GlobalName, true); }
        return entries.Count == 0 ? default : new(entries.Values.OrderBy(static e => e.FullyQualifiedName, StringComparer.Ordinal));
    }

    private static bool TryParseStructUnionCases(
        INamedTypeSymbol unionSymbol,
        Compilation compilation,
        ImmutableArray<ITypeSymbol> cases,
        out DiagnosticDescriptor? error,
        out string? errorDetail,
        out EquatableArray<StructUnionCaseRef> caseRefs)
    {
        error = null;
        errorDetail = null;
        caseRefs = default;

        if (cases.IsDefaultOrEmpty) { return Fail(out error, out errorDetail, InvalidOfficialUnionCaseList, "at least one case type is required"); }
        if (cases.Length > 255) { return Fail(out error, out errorDetail, InvalidOfficialUnionCaseList, "at most 255 case types are supported"); }

        List<StructUnionCaseRef> collected = [with(cases.Length)];

        foreach (ITypeSymbol item in cases)
        {
            if (item is not INamedTypeSymbol boundSymbol || HasErrorType(boundSymbol)) { return Fail(out error, out errorDetail, InvalidOfficialUnionCaseList, "case type could not be resolved"); }

            if (SymbolEqualityComparer.Default.Equals(boundSymbol, unionSymbol)) { return Fail(out error, out errorDetail, InvalidOfficialUnionCaseList, "union cannot include itself as a case"); }

            string displayName = boundSymbol.ToDisplayString();
            INamedTypeSymbol? cborType = boundSymbol.AllInterfaces.FirstOrDefault(i => i.ToDisplayString() == Parser.ICborTypeFullName);
            if (boundSymbol.TypeKind is not (TypeKind.Class or TypeKind.Struct) || boundSymbol.IsAbstract || boundSymbol.IsStatic || boundSymbol.IsRefLikeType
                || Parser.HasCborUnionAttribute(boundSymbol)
                || boundSymbol.IsUnion
                || cborType is null) { return Fail(out error, out errorDetail, InvalidOfficialUnionCaseType, displayName); }

            bool hasCodegenAttr = boundSymbol.GetAttributes().Any(a =>
                a.AttributeClass?.ToDisplayString() is Parser.CborSerializable or Parser.PlutusData);
            bool isExternal = !SymbolEqualityComparer.Default.Equals(boundSymbol.ContainingAssembly, unionSymbol.ContainingAssembly);
            bool isConstructedOrExternal = !SymbolEqualityComparer.Default.Equals(boundSymbol, boundSymbol.OriginalDefinition) || isExternal;
            bool hasManualReadWrite = HasPublicStaticReadWrite(boundSymbol, compilation);

            SerializableTypeMetadata? boundMetadata = null;
            if (!hasCodegenAttr || isConstructedOrExternal)
            {
                boundMetadata = Parser.ParseSymbolWireShape(boundSymbol, compilation);
            }
            else if (boundSymbol.GetAttributes().All(a =>
                a.AttributeClass?.ToDisplayString() is not (Parser.CborMapFullName or Parser.CborListFullName or Parser.CborConstrFullName or Parser.PlutusData)))
            {
                SerializableTypeMetadata localContainer = Parser.ParseSymbolWireShape(boundSymbol, compilation);
                if (localContainer.SerializationType == SerializationType.Container && localContainer.Properties.Count == 0 && !hasManualReadWrite) { return Fail(out error, out errorDetail, InvalidOfficialUnionCaseType, displayName); }
            }

            if (boundMetadata?.HasAmbiguousExternalWireOrder == true
                || ((!hasCodegenAttr || (boundMetadata is { SerializationType: SerializationType.Container } && boundMetadata.Properties.Count == 0))
                    && !hasManualReadWrite)) { return Fail(out error, out errorDetail, InvalidOfficialUnionCaseType, displayName); }

            string boundFullName = boundSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string boundIdentifier = boundSymbol.TypeArguments.Length == 0
                ? boundSymbol.Name
                : $"{boundSymbol.Name}<{string.Join(", ", boundSymbol.TypeArguments.Select(ta => ta.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)))}>";
            bool hasStructRaw = boundSymbol.IsValueType && cborType.GetMembers("Raw").FirstOrDefault() is IPropertySymbol raw
                && SymbolEqualityComparer.Default.Equals(boundSymbol.FindImplementationForInterfaceMember(raw)?.ContainingType, boundSymbol);
            collected.Add(new StructUnionCaseRef(isExternal ? null : SymbolKey(boundSymbol), boundFullName, boundIdentifier,
                boundSymbol.Name, boundSymbol.IsValueType, hasStructRaw, boundMetadata));
        }

        caseRefs = new(collected);
        return true;
    }

    private static bool HasErrorType(ITypeSymbol type) =>
        type.TypeKind == TypeKind.Error
        || (type is INamedTypeSymbol named && !named.IsUnboundGenericType
            && (named.TypeArguments.Any(HasErrorType) || (named.ContainingType is { } containing && HasErrorType(containing))))
        || (type is IArrayTypeSymbol arr && HasErrorType(arr.ElementType));

    private static bool Fail(out DiagnosticDescriptor? error, out string? errorDetail, DiagnosticDescriptor descriptor, string detail)
    {
        error = descriptor;
        errorDetail = detail;
        return false;
    }

    private static bool HasPublicStaticReadWrite(INamedTypeSymbol caseSymbol, Compilation compilation)
    {
        ITypeSymbol byteType = compilation.GetSpecialType(SpecialType.System_Byte);
        INamedTypeSymbol? memory = compilation.GetTypeByMetadataName("System.ReadOnlyMemory`1")?.Construct(byteType);
        INamedTypeSymbol? writer = compilation.GetTypeByMetadataName("System.Buffers.IBufferWriter`1")?.Construct(byteType);
        if (memory is null || writer is null) { return false; }

        bool hasRead = caseSymbol.GetMembers("Read").OfType<IMethodSymbol>().Any(m =>
            m.IsStatic && !m.IsAbstract && !m.IsVirtual && m.DeclaredAccessibility == Accessibility.Public && m.Arity == 0
            && m.Parameters.Length == 2 && m.ReturnNullableAnnotation != NullableAnnotation.Annotated
            && SymbolEqualityComparer.Default.Equals(m.ReturnType, caseSymbol)
            && m.Parameters[0].RefKind == RefKind.None && SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, memory)
            && m.Parameters[1].RefKind == RefKind.Out && m.Parameters[1].Type.SpecialType == SpecialType.System_Int32);

        bool hasWrite = caseSymbol.GetMembers("Write").OfType<IMethodSymbol>().Any(m =>
            m.IsStatic && !m.IsAbstract && !m.IsVirtual && m.DeclaredAccessibility == Accessibility.Public && m.Arity == 0
            && m.ReturnsVoid && m.Parameters.Length == 2
            && m.Parameters[0].RefKind == RefKind.None && SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, writer)
            && m.Parameters[1].RefKind == RefKind.None && SymbolEqualityComparer.Default.Equals(m.Parameters[1].Type, caseSymbol));

        return hasRead && hasWrite;
    }

    private static UnionReaderKind GetUnionReaderKind(INamedTypeSymbol symbol, Compilation compilation)
    {
        ImmutableArray<ISymbol> members = symbol.GetMembers("Read");
        if (members.IsEmpty)
        {
            return UnionReaderKind.Generated;
        }

        ITypeSymbol byteType = compilation.GetSpecialType(SpecialType.System_Byte);
        INamedTypeSymbol? memory = compilation.GetTypeByMetadataName("System.ReadOnlyMemory`1")?.Construct(byteType);
        INamedTypeSymbol? span = compilation.GetTypeByMetadataName("System.ReadOnlySpan`1")?.Construct(byteType);
        UnionReaderKind kind = UnionReaderKind.Generated;
        foreach (ISymbol member in members)
        {
            if (member is not IMethodSymbol method || method.Parameters.Length is not (1 or 2))
            {
                continue;
            }
            IParameterSymbol input = method.Parameters[0];
            bool inputIsMemory = SymbolEqualityComparer.Default.Equals(input.Type, memory);
            bool byValueMemory = inputIsMemory && input.RefKind == RefKind.None;
            if (method.Parameters.Length == 1)
            {
                // The generator owns the convenience reader, even when the length overload is declared.
                if (byValueMemory && method.Arity == 0)
                {
                    return UnionReaderKind.Invalid;
                }
                continue;
            }

            IParameterSymbol count = method.Parameters[1];
            bool swapped = SymbolEqualityComparer.Default.Equals(count.Type, memory)
                && (input.RefKind != RefKind.None || IsCountType(input.Type.SpecialType));
            bool spanWithCount = count.RefKind != RefKind.None && SymbolEqualityComparer.Default.Equals(input.Type, span);
            if (!inputIsMemory && !swapped && !spanWithCount)
            {
                continue;
            }
            // By-value context, including an int era, does not occupy the consumed-length slot.
            if (byValueMemory && count.RefKind == RefKind.None
                && (!IsCountType(count.Type.SpecialType) || count.Type.SpecialType == SpecialType.System_Int32))
            {
                continue;
            }
            if (!byValueMemory || count.RefKind != RefKind.Out || count.Type.SpecialType != SpecialType.System_Int32
                || !method.IsStatic || method.IsAbstract || method.IsVirtual || method.Arity != 0
                || method.DeclaredAccessibility != Accessibility.Public || method.RefKind != RefKind.None
                || method.ReturnNullableAnnotation == NullableAnnotation.Annotated
                || !SymbolEqualityComparer.Default.Equals(method.ReturnType, symbol))
            {
                return UnionReaderKind.Invalid;
            }
            kind = UnionReaderKind.Declared;
        }
        return kind;
    }

    private static bool IsCountType(SpecialType type) => type is SpecialType.System_SByte or SpecialType.System_Byte
        or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32
        or SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_IntPtr or SpecialType.System_UIntPtr;

    // Only source-assembly ancestors can be union candidates. Use original metadata names
    // within that assembly (including generic arity and file-local identity), not display names.
    private static string SymbolKey(INamedTypeSymbol symbol)
    {
        INamedTypeSymbol definition = symbol.OriginalDefinition;
        return definition.ContainingType is { } parent ? SymbolKey(parent) + "+" + definition.MetadataName
            : definition.ContainingNamespace.IsGlobalNamespace ? definition.MetadataName
            : definition.ContainingNamespace.ToDisplayString() + "." + definition.MetadataName;
    }

    private static IEnumerable<string> ContainerKeys(INamedTypeSymbol symbol)
    {
        for (INamedTypeSymbol? parent = symbol.ContainingType; parent is not null; parent = parent.ContainingType)
        {
            yield return SymbolKey(parent);
        }
    }

    private static IEnumerable<INamedTypeSymbol> AncestorDefinitions(INamedTypeSymbol symbol)
    {
        if (symbol.BaseType is null)
        {
            yield break;
        }

        foreach (INamedTypeSymbol iface in symbol.AllInterfaces)
        {
            yield return iface.OriginalDefinition;
        }
        for (INamedTypeSymbol? current = symbol.BaseType; current is not null; current = current.BaseType)
        {
            yield return current.OriginalDefinition;
        }
    }

    private static IOrderedEnumerable<ParsedType> OrderByDeclaration(IEnumerable<ParsedType> types) => types
        .OrderBy(type => type.Path, StringComparer.Ordinal).ThenBy(type => type.Start).ThenBy(type => type.SymbolName, StringComparer.Ordinal);

    private static EquatableArray<SerializableTypeMetadata> JoinCases(ImmutableArray<ParsedType> types)
    {
        // Distinct symbols can still share an emitted name, e.g. file-local types or incomplete edits.
        ParsedType[] unique = [.. types.GroupBy(type => NormalizeTypeName(type.Metadata.FullyQualifiedName), StringComparer.Ordinal)
            .Select(group => OrderByDeclaration(group).First())];
        Dictionary<string, ParsedType> bySymbolKey = [];
        foreach (ParsedType item in OrderByDeclaration(unique))
        {
            if (!bySymbolKey.ContainsKey(item.SymbolName))
            {
                bySymbolKey[item.SymbolName] = item;
            }
        }
        ILookup<string, ParsedType> nested = unique.SelectMany(type => type.Containers.Select(parent => (parent, type)))
            .ToLookup(entry => entry.parent, entry => entry.type, StringComparer.Ordinal);
        ILookup<string, ParsedType> derived = unique.SelectMany(type => type.Ancestors.Select(parent => (parent, type)))
            .ToLookup(entry => entry.parent, entry => entry.type, StringComparer.Ordinal);
        Dictionary<ParsedType, SerializableTypeMetadata> resolved = [];
        HashSet<ParsedType> visiting = [];
        // The cases of a valid lazy union also carry the view state.
        HashSet<string> lazyCases = [.. unique.Where(static type => type.Metadata is { IsLazyUnion: true, UnionError: null })
            .SelectMany(static type => type.Metadata.StructUnionCases.Select(static caseRef => caseRef.LocalSymbolKey)).OfType<string>()];
        return new(unique.Select(type => lazyCases.Contains(type.SymbolName) ? Resolve(type) with { IsLazyCase = true } : Resolve(type)));

        SerializableTypeMetadata Resolve(ParsedType type)
        {
            if (type.Metadata.SerializationType != SerializationType.Union || type.Metadata.UnionError is not null || !visiting.Add(type))
            {
                return type.Metadata;
            }
            if (!resolved.TryGetValue(type, out SerializableTypeMetadata metadata))
            {
                if (type.Metadata.IsStructUnion)
                {
                    List<SerializableTypeMetadata> cases = [with(type.Metadata.StructUnionCases.Count)];
                    foreach (StructUnionCaseRef caseRef in type.Metadata.StructUnionCases)
                    {
                        SerializableTypeMetadata? local = caseRef.LocalSymbolKey is { } key && bySymbolKey.TryGetValue(key, out ParsedType? found)
                            ? found.Metadata : null;
                        SerializableTypeMetadata? caseMeta = caseRef.BoundMetadata ?? local;
                        if (caseMeta is null)
                        {
                            _ = visiting.Remove(type);
                            return type.Metadata with { UnionError = InvalidOfficialUnionCaseType, UnionErrorDetail = caseRef.BoundIdentifier };
                        }
                        cases.Add(caseMeta with
                        {
                            FullyQualifiedName = caseRef.BoundTypeFullName,
                            Indentifier = caseRef.BoundIdentifier,
                            BaseIdentifier = caseRef.BaseIdentifier,
                            IsValueType = caseRef.IsValueType,
                            HasStructRawImplementation = caseRef.HasStructRawImplementation || (local is not null && Emitter.EmitsRecordStructRaw(local))
                        });
                    }
                    metadata = type.Metadata with { ChildTypes = new(cases) };
                }
                else if (type.Closed is { } closed)
                {
                    metadata = ResolveClosed(type.Metadata, closed);
                }
                else
                {
                    HashSet<string> seen = [];
                    metadata = type.Metadata with
                    {
                        ChildTypes = new(OrderByDeclaration(nested[type.SymbolName]).Concat(OrderByDeclaration(derived[type.SymbolName]))
                            .Where(candidate => seen.Add(candidate.Metadata.FullyQualifiedName)).Select(Resolve))
                    };
                }
                resolved.Add(type, metadata);
            }
            _ = visiting.Remove(type);
            return metadata;
        }

        SerializableTypeMetadata ResolveClosed(SerializableTypeMetadata metadata, ClosedCases closed)
        {
            if (!closed.IsComplete) { return Fail("Roslyn's derived-type set is incomplete"); }

            List<ParsedType> cases = [with(closed.Keys.Count)];
            foreach (string key in closed.Keys)
            {
                if (!bySymbolKey.TryGetValue(key, out ParsedType? candidate)) { return Fail($"case '{key}' has no CBOR candidate"); }
                cases.Add(candidate);
            }

            EquatableArray<SerializableTypeMetadata> children = new(OrderByDeclaration(cases).Select(Resolve));
            SerializableTypeMetadata? invalid = children.FirstOrDefault(LacksUsableCodec);
            if (invalid is not null) { return Fail($"case '{invalid.FullyQualifiedName}' has no usable CBOR codec"); }
            return metadata with { ChildTypes = children };

            SerializableTypeMetadata Fail(string detail) => metadata with { UnionError = InvalidClosedUnionDiscovery, UnionErrorDetail = detail };
        }
    }

    private static ImmutableArray<EmissionInput> CreateEmissionInputs(EquatableArray<SerializableTypeMetadata> models)
    {
        ImmutableDictionary<string, SerializableTypeMetadata> registry = models.ToImmutableDictionary(
            model => NormalizeTypeName(model.FullyQualifiedName), StringComparer.Ordinal);
        return [.. models.Select(model => new EmissionInput(model,
            model.UnionError is null && model.SerializationType == SerializationType.Union && model.UnionReader == UnionReaderKind.Generated
                ? UnionEmitter.GetShapeDependencies(model, registry) : default))];
    }

    private sealed record Candidate(ParsedType Type, Location? UnionLocation, EquatableArray<(Location Location, string Field)> UnchunkedBytes, OrderInversion? OutOfOrder,
        EquatableArray<(Location Location, string Field, string? Leaf)> NonPlutusFields, Location? LooseFields, EquatableArray<Diagnostic> Refusals, EquatableArray<Diagnostic> Diagnostics);
    private sealed record OrderInversion(Location Location, string Field, int Order, string Previous, string PreviousOrder);
    private sealed record ParsedType(SerializableTypeMetadata Metadata, string SymbolName, string Path, int Start,
        EquatableArray<string> Containers, EquatableArray<string> Ancestors, ClosedCases? Closed);
    private sealed record ClosedCases(bool IsComplete, EquatableArray<string> Keys);
    private sealed record ClosedGenericCandidate(RegistrationEntry Entry, string? LocalDefinitionKey);
    private sealed record HashCandidate(HashModel Model, bool IsValid, string Path, TextSpan Span, LinePositionSpan LineSpan);
    private sealed record EmissionInput(SerializableTypeMetadata Metadata, EquatableArray<SerializableTypeMetadata> ShapeDependencies);
}
